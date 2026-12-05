#!/usr/bin/env python3
"""
reconcile.py — автоматическая сверка выставленных счетов с банковскими платежами.

Принимает два CSV-файла и дату сверки и формирует:
  - reconciliation.csv — результаты по каждому счёту (с учётом статусов и возвратов),
  - exceptions.csv     — расхождения и отбракованные записи с причиной и действием,
  - summary.json       — итоговые показатели (по валютам, по клиентам, контрольные суммы).

Использование:
    python reconcile.py INVOICES.csv PAYMENTS.csv AS_OF [--output-dir DIR]

Пример:
    python reconcile.py invoices.csv payments.csv 2026-11-30

Правила:
  - операции после даты сверки не участвуют в расчётах (проставляются в exceptions);
  - полностью идентичные операции с одинаковым идентификатором учитываются один раз;
  - конфликтующие операции с одинаковым идентификатором исключаются целиком;
  - отрицательная сумма — возврат по счёту;
  - отменённые счета не формируют дебиторскую задолженность;
  - платёж зачитывается только при совпадении покупателя, валюты и номера действующего счёта;
  - платежи без номера счёта не распределяются автоматически;
  - переплаты учитываются отдельно и не зачитываются на другие счета;
  - задолженность считается просроченной, если срок оплаты строго меньше даты сверки;
  - разные валюты не суммируются и не пересчитываются;
  - арифметика — точные десятичные числа (Decimal), без округления в промежуточных шагах.

Исходные файлы не изменяются. Результаты зависят только от входных данных и даты сверки
(повторный запуск с теми же входами даёт идентичный результат).
"""
from __future__ import annotations

import argparse
import csv
import json
import os
import re
import sys
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import date
from decimal import Decimal, InvalidOperation, getcontext

getcontext().prec = 28
TWO = Decimal("0.01")
ZERO = Decimal("0")
VALID_INVOICE_STATUSES = {"ACTIVE", "CANCELLED"}


# ───────────────────────────────────────────────────────────────────────────
# Парсинг
# ───────────────────────────────────────────────────────────────────────────

def parse_iso_date(text: str):
    """Возвращает date или None, если строка пустая/некорректная (YYYY-MM-DD)."""
    t = (text or "").strip()
    if len(t) != 10 or t[4] != "-" or t[7] != "-":
        return None
    try:
        return date.fromisoformat(t)
    except ValueError:
        return None


def parse_amount(text):
    """
    Возвращает Decimal или None, если сумма некорректна.
    Принимает: "120000", "120000.50", "120000,50", "1 200 000", "1,200,000.50", "1.200.000,50".
    Запятые и точки — разделители тысяч (группы по 3 цифры) или десятичный разделитель (одна позиция).
    """
    t = (text or "").strip()
    if not t:
        return None
    sign = "+"
    if t[0] in "+-":
        sign = t[0]
        t = t[1:].strip()
    # убираем пробелы и подчёркивания (разделители тысяч)
    t = re.sub(r"[ \u00a0_]", "", t)
    if not t:
        return None
    dots, commas = t.count("."), t.count(",")

    if dots and commas:
        # правый разделитель — десятичный, левый — тысяч
        if t.rfind(".") > t.rfind(","):
            dec_sep, thou_sep = ".", ","
        else:
            dec_sep, thou_sep = ",", "."
        idx = t.rfind(dec_sep)
        int_orig, frac_part = t[:idx], t[idx + 1:]
        if not frac_part.isdigit():
            return None
        groups = int_orig.split(thou_sep)
        if len(groups) > 1:
            if not (groups[0].isdigit() and 1 <= len(groups[0]) <= 3):
                return None
            for g in groups[1:]:
                if not g.isdigit() or len(g) != 3:
                    return None
        int_part = "".join(groups)
        if not int_part.isdigit():
            return None
        number = int_part + "." + frac_part
    elif dots == 1 and commas == 0:
        number = t  # одна точка — десятичная
    elif commas == 1 and dots == 0:
        number = t.replace(",", ".")  # одна запятая — десятичная
    elif dots > 1 and commas == 0:
        groups = t.split(".")
        if not groups[0].isdigit() or not (1 <= len(groups[0]) <= 3):
            return None
        if not all(g.isdigit() and len(g) == 3 for g in groups[1:]):
            return None
        number = "".join(groups)
    elif commas > 1 and dots == 0:
        groups = t.split(",")
        if not groups[0].isdigit() or not (1 <= len(groups[0]) <= 3):
            return None
        if not all(g.isdigit() and len(g) == 3 for g in groups[1:]):
            return None
        number = "".join(groups)
    else:
        # без разделителей — целое число
        number = t
    try:
        value = Decimal(sign + number)
    except InvalidOperation:
        return None
    if not value.is_finite():
        return None
    return value


def normalize_currency(text) -> str:
    return (text or "").strip().upper()


def normalize_customer(text) -> str:
    return (text or "").strip().upper()


def normalize_status(text) -> str:
    return (text or "").strip().upper()


def normalize_text(text) -> str:
    return (text or "").strip()


# ───────────────────────────────────────────────────────────────────────────
# Модели
# ───────────────────────────────────────────────────────────────────────────

@dataclass
class Invoice:
    row_no: int
    invoice_id: str
    customer: str
    currency: str
    amount: Decimal | None
    due_date: date | None
    status: str
    raw_amount: str = ""
    raw_due_date: str = ""


@dataclass
class Payment:
    row_no: int
    payment_id: str
    paid_date: date | None
    customer: str
    currency: str
    amount: Decimal | None
    invoice_id: str
    raw_date: str = ""
    raw_amount: str = ""


@dataclass
class Problem:
    exception_type: str
    severity: str
    source: str
    detail: str
    recommended_action: str


@dataclass
class InvoiceResult:
    invoice: Invoice
    valid_payments: list[Payment] = field(default_factory=list)
    gross_payments: Decimal = ZERO
    net_payments: Decimal = ZERO
    applied: Decimal = ZERO
    overpayment: Decimal = ZERO
    balance: Decimal = ZERO
    overdue: bool = False
    note: str = ""


# ───────────────────────────────────────────────────────────────────────────
# Чтение CSV
# ───────────────────────────────────────────────────────────────────────────

def read_csv(path):
    """Возвращает (header, rows): header — нормализованные (lower) имена колонок; rows — list[dict]."""
    with open(path, newline="", encoding="utf-8-sig") as f:
        reader = csv.DictReader(f)
        rows = list(reader)
        header = [(c or "").strip().lower() for c in (reader.fieldnames or [])]
    return header, rows


def fetch(row, name):
    for k, v in row.items():
        if (k or "").strip().lower() == name:
            return v or ""
    return ""


def parse_invoices(rows):
    invoices: list[Invoice] = []
    for i, row in enumerate(rows, start=2):  # строка 1 — заголовок
        if all((v or "").strip() == "" for v in row.values()):
            continue
        invoices.append(Invoice(
            row_no=i,
            invoice_id=normalize_text(fetch(row, "invoice_id")),
            customer=normalize_customer(fetch(row, "customer")),
            currency=normalize_currency(fetch(row, "currency")),
            amount=parse_amount(fetch(row, "amount")),
            due_date=parse_iso_date(fetch(row, "due_date")),
            status=normalize_status(fetch(row, "status")),
            raw_amount=normalize_text(fetch(row, "amount")),
            raw_due_date=normalize_text(fetch(row, "due_date")),
        ))
    return invoices


def parse_payments(rows):
    payments: list[Payment] = []
    for i, row in enumerate(rows, start=2):
        if all((v or "").strip() == "" for v in row.values()):
            continue
        payments.append(Payment(
            row_no=i,
            payment_id=normalize_text(fetch(row, "payment_id")),
            paid_date=parse_iso_date(fetch(row, "date")),
            customer=normalize_customer(fetch(row, "customer")),
            currency=normalize_currency(fetch(row, "currency")),
            amount=parse_amount(fetch(row, "amount")),
            invoice_id=normalize_text(fetch(row, "invoice_id")),
            raw_date=normalize_text(fetch(row, "date")),
            raw_amount=normalize_text(fetch(row, "amount")),
        ))
    return payments


# ───────────────────────────────────────────────────────────────────────────
# Дедупликация и конфликты платежей
# ───────────────────────────────────────────────────────────────────────────

def payment_fingerprint(p: Payment):
    return (
        p.paid_date.isoformat() if p.paid_date else "",
        p.customer,
        p.currency,
        p.amount,           # Decimal: сравнение по значению
        p.invoice_id,
    )


def deduplicate_payments(payments):
    """
    Возвращает (valid, exceptions):
    - valid — платежи без дублей и без конфликтующих идентификаторов;
    - exceptions — расхождения, связанные с дублями и конфликтами идентификаторов.
    """
    groups: dict[str, list[Payment]] = defaultdict(list)
    no_id: list[Payment] = []
    for p in payments:
        if not p.payment_id:
            no_id.append(p)
        else:
            groups[p.payment_id].append(p)

    exceptions: list[Problem] = []
    valid: list[Payment] = []

    for p in no_id:
        exceptions.append(Problem(
            "missing_payment_id", "warning",
            f"payments.csv, строка {p.row_no}",
            f"операция без идентификатора ({fmt_amount(p.amount)} {p.currency}, {p.customer or '?'})",
            "Добавить идентификатор операции в исходный реестр.",
        ))
        valid.append(p)

    for pid in sorted(groups):
        group = groups[pid]
        if len(group) == 1:
            valid.append(group[0])
            continue
        fingerprints = {payment_fingerprint(p) for p in group}
        if len(fingerprints) == 1:
            valid.append(group[0])
            exceptions.append(Problem(
                "duplicate_operation", "info",
                f"payments.csv, строки {', '.join(str(p.row_no) for p in group)}",
                f"{len(group)} идентичные операции с идентификатором {pid} — учитывается один раз",
                "Удалить дублирующую строку из исходного реестра (или подтвердить корректность обоих записей).",
            ))
        else:
            rows = ", ".join(str(p.row_no) for p in group)
            details = "; ".join(
                f"строка {p.row_no}: {p.paid_date.isoformat() if p.paid_date else '?'} "
                f"{p.customer or '?'} {p.currency or '?'} {fmt_amount(p.amount)} "
                f"счёт {p.invoice_id or '<пусто>'}"
                for p in group
            )
            exceptions.append(Problem(
                "conflicting_payment_id", "error",
                f"payments.csv, строки {rows}",
                f"конфликтующие операции с идентификатором {pid}: {details}",
                "Выяснить обстоятельства с банком/кассой; все записи по идентификатору не учтены автоматически.",
            ))

    valid.sort(key=lambda p: (p.paid_date or date(1800, 1, 1), p.row_no))
    return valid, exceptions


# ───────────────────────────────────────────────────────────────────────────
# Классификация платежей
# ───────────────────────────────────────────────────────────────────────────

ACTION_BY_REASON = {
    "no_invoice_reference": (
        "Направить операцию в бухгалтерию для ручного распределения по счёт-фактурам; "
        "не зачитывать автоматически."
    ),
    "unknown_invoice": (
        "Проверить источник платежа: если счёт подан в реестр неправильно — исправить реестр; "
        "если платеж легитимен — добавить счёт в реестр."
    ),
    "cancelled_invoice": (
        "Проверить основания отмены счёта и цель платежа: вернуть средства покупателю или "
        "засчитать на действующий счёт."
    ),
    "currency_mismatch": (
        "Проверить валюту операции в банковском выписке; при подтверждении — запросить "
        "корректную оплату в валюте счёта."
    ),
    "customer_mismatch": (
        "Проверить корректность платежа: перераспределить на действующий счёт нужного покупателя "
        "или вернуть."
    ),
}


def validate_and_classify(payments, invoice_map, as_of):
    """
    Возвращает (applied, unallocated, used, exceptions):
    - applied: (Payment, Invoice) — пригодные для зачёта;
    - unallocated: (Payment, reason, detail) — полученные, но не зачтённые;
    - used: все пригодные к учёту (не отброшенные) платежи;
    - exceptions: список расхождений.
    """
    applied: list[tuple[Payment, Invoice]] = []
    unallocated: list[tuple[Payment, str, str]] = []
    used: list[Payment] = []
    exceptions: list[Problem] = []

    for p in payments:
        src = f"payments.csv, строка {p.row_no}"
        if p.paid_date is None:
            exceptions.append(Problem(
                "invalid_payment_date", "error", src,
                f"некорректная или пустая дата операции ({p.raw_date!r})",
                "Исправить дату операции в исходном реестре и повторить сверку.",
            ))
            continue
        if p.amount is None:
            exceptions.append(Problem(
                "invalid_payment_amount", "error", src,
                f"некорректная или пустая сумма операции ({p.raw_amount!r})",
                "Исправить сумму операции в исходном реестре и повторить сверку.",
            ))
            continue
        if not p.currency:
            exceptions.append(Problem(
                "missing_currency", "error", src,
                f"операция без валюты ({p.payment_id or 'без id'})",
                "Указать валюту операции в исходном реестре.",
            ))
            continue
        if not p.customer:
            exceptions.append(Problem(
                "missing_customer", "error", src,
                f"операция без покупателя ({p.payment_id or 'без id'})",
                "Указать покупателя операции в исходном реестре.",
            ))
            continue
        if p.paid_date > as_of:
            exceptions.append(Problem(
                "after_as_of_date", "info", src,
                f"операция {p.payment_id or 'без id'} от {p.paid_date.isoformat()} после даты сверки {as_of.isoformat()}",
                "Не учитывается в расчётах; включить в следующую сверку (период следующего цикла).",
            ))
            continue

        used.append(p)

        if not p.invoice_id:
            unallocated.append((p, "no_invoice_reference", "платёж без номера счёта"))
            continue

        inv = invoice_map.get(p.invoice_id)
        if inv is None:
            unallocated.append((p, "unknown_invoice", f"счёт {p.invoice_id} отсутствует в реестре"))
            continue
        if inv.status == "CANCELLED":
            unallocated.append((p, "cancelled_invoice", f"счёт {p.invoice_id} отменён"))
            continue
        if inv.currency != p.currency:
            unallocated.append((p, "currency_mismatch",
                                f"валюта счёта {inv.currency}, валюта платежа {p.currency}"))
            continue
        if inv.customer != p.customer:
            unallocated.append((p, "customer_mismatch",
                                f"покупатель счёта {inv.customer}, покупатель платежа {p.customer}"))
            continue

        applied.append((p, inv))

    for p, reason, detail in unallocated:
        exceptions.append(Problem(
            reason,
            "error" if reason == "unknown_invoice" else "warning",
            f"payments.csv, строка {p.row_no}",
            f"платёж {p.payment_id or 'без id'}, {fmt_amount(p.amount)} {p.currency}: {detail}",
            ACTION_BY_REASON.get(reason, "Проверить операцию вручную."),
        ))

    return applied, unallocated, used, exceptions


def fmt_amount(amount) -> str:
    return f"{amount:.2f}" if amount is not None else "<некорректно>"


# ───────────────────────────────────────────────────────────────────────────
# Расчёты по одному счёту
# ───────────────────────────────────────────────────────────────────────────

def summarize_invoice(inv: Invoice, payments):
    gross = sum((p.amount for p in payments if p.amount > 0), ZERO)
    net = sum((p.amount for p in payments), ZERO)
    amount = inv.amount if inv.amount is not None else ZERO
    if net >= amount:
        applied = amount
        overpayment = net - amount
    else:
        applied = max(net, ZERO)
        overpayment = ZERO
    balance = max(amount - applied, ZERO)
    return InvoiceResult(
        invoice=inv,
        valid_payments=list(payments),
        gross_payments=gross,
        net_payments=net,
        applied=applied,
        overpayment=overpayment,
        balance=balance,
    )


# ───────────────────────────────────────────────────────────────────────────
# Основная обработка
# ───────────────────────────────────────────────────────────────────────────

def run(invoices_path, payments_path, as_of, out_dir=None):
    # ---- загрузка и валидация заголовков ----
    try:
        inv_header, inv_rows = read_csv(invoices_path)
    except (OSError, csv.Error) as e:
        raise SystemExit(f"Ошибка чтения реестра счетов {invoices_path}: {e}")
    try:
        pay_header, pay_rows = read_csv(payments_path)
    except (OSError, csv.Error) as e:
        raise SystemExit(f"Ошибка чтения выписки платежей {payments_path}: {e}")

    required_invoice_cols = ["invoice_id", "customer", "currency", "amount", "due_date", "status"]
    required_payment_cols = ["payment_id", "date", "customer", "currency", "amount", "invoice_id"]
    missing_inv = [c for c in required_invoice_cols if c not in inv_header]
    if missing_inv:
        raise SystemExit(f"В реестре счетов отсутствуют колонки: {', '.join(missing_inv)}")
    missing_pay = [c for c in required_payment_cols if c not in pay_header]
    if missing_pay:
        raise SystemExit(f"В выписке платежей отсутствуют колонки: {', '.join(missing_pay)}")

    invoices_raw = parse_invoices(inv_rows)
    payments_raw = parse_payments(pay_rows)

    # ---- валидация счетов ----
    invoice_problems: list[Problem] = []
    invoices_valid: list[Invoice] = []
    invoice_map: dict[str, Invoice] = {}
    seen_ids: set[str] = set()

    for inv in invoices_raw:
        src = f"invoices.csv, строка {inv.row_no}"
        bad = False
        if not inv.invoice_id:
            invoice_problems.append(Problem(
                "missing_invoice_id", "error", src,
                "счёт без номера",
                "Указать идентификатор счёта в исходном реестре.",
            ))
            bad = True
        if inv.amount is None:
            invoice_problems.append(Problem(
                "invalid_invoice_amount", "error", src,
                f"некорректная или пустая сумма счёта ({inv.raw_amount!r})",
                "Исправить сумму счёта в исходном реестре.",
            ))
            bad = True
        if inv.due_date is None:
            invoice_problems.append(Problem(
                "invalid_due_date", "error", src,
                f"некорректная или пустая дата срока счёта ({inv.raw_due_date!r})",
                "Исправить дату срока счёта в исходном реестре.",
            ))
            bad = True
        if inv.status not in VALID_INVOICE_STATUSES:
            invoice_problems.append(Problem(
                "invalid_invoice_status", "error", src,
                f"неизвестный статус счёта '{inv.status or '<пусто>'}' (допустимые: ACTIVE, CANCELLED)",
                "Исправить статус счёта в исходном реестре.",
            ))
            bad = True
        if not inv.currency:
            invoice_problems.append(Problem(
                "missing_currency", "error", src,
                f"счёт {inv.invoice_id or 'без номера'} без валюты",
                "Указать валюту счёта в исходном реестре.",
            ))
            bad = True
        if not inv.customer:
            invoice_problems.append(Problem(
                "missing_customer", "error", src,
                f"счёт {inv.invoice_id or 'без номера'} без покупателя",
                "Указать покупателя счёта в исходном реестре.",
            ))
            bad = True
        if bad:
            continue
        if inv.invoice_id in seen_ids:
            invoice_problems.append(Problem(
                "duplicate_invoice_id", "warning", src,
                f"повторный номер счёта {inv.invoice_id} (первый — строка "
                f"{invoice_map[inv.invoice_id].row_no}); повторный счёт исключается",
                "Удалить дублирующую строку из исходного реестра.",
            ))
            continue
        seen_ids.add(inv.invoice_id)
        invoice_map[inv.invoice_id] = inv
        invoices_valid.append(inv)

    exceptions: list[Problem] = list(invoice_problems)

    # информационная запись об отменённых счетах (не формируют дебиторку)
    for inv in invoices_valid:
        if inv.status == "CANCELLED":
            exceptions.append(Problem(
                "cancelled_invoice", "info",
                f"invoices.csv, строка {inv.row_no}",
                f"счёт {inv.invoice_id} ({inv.customer}, {inv.currency}, "
                f"{format(inv.amount, '.2f')}) отменён — не учитывается в дебиторской задолженности",
                "Мониторить состояние; при необходимости возврата — обработать через бухгалтерию.",
            ))

    # сортировка по приоритету: ошибки -> предупреждения -> информационные
    SEVERITY_RANK = {"error": 0, "warning": 1, "info": 2}
    exceptions_sort_key = lambda e: (SEVERITY_RANK.get(e.severity, 3), e.source, e.exception_type)

    # ---- дублирование/конфликты платежей ----
    deduped_payments, dedup_problems = deduplicate_payments(payments_raw)
    exceptions.extend(dedup_problems)

    # ---- классификация платежей ----
    applied, unallocated, used, classify_exceptions = validate_and_classify(
        deduped_payments, invoice_map, as_of
    )
    exceptions.extend(classify_exceptions)
    exceptions.sort(key=exceptions_sort_key)

    # ---- расчёты по счетам ----
    per_invoice: dict[str, list[Payment]] = defaultdict(list)
    for p, inv in applied:
        per_invoice[inv.invoice_id].append(p)

    results: list[InvoiceResult] = []
    for inv in invoices_valid:
        r = summarize_invoice(inv, per_invoice.get(inv.invoice_id, []))
        if inv.status == "CANCELLED":
            # отменённый счёт не формирует дебиторскую задолженность
            r.applied = ZERO
            r.overpayment = ZERO
            r.balance = ZERO
            r.overdue = False
        else:
            r.overdue = bool(inv.due_date and inv.due_date < as_of and r.balance > 0)
        notes = []
        if inv.status == "CANCELLED":
            notes.append("отменён — не формирует дебиторскую задолженность")
        if r.overdue:
            notes.append("просрочен")
        if r.overpayment > 0:
            notes.append(f"переплата {r.overpayment:.2f} {inv.currency}")
        if r.net_payments < 0:
            notes.append("поступления отрицательны — возврат превысил поступления")
        r.note = "; ".join(notes)
        results.append(r)

    active = [r for r in results if r.invoice.status == "ACTIVE"]
    cancelled = [r for r in results if r.invoice.status == "CANCELLED"]

    # ---- валовые и чистые поступления (по факту, без приложений) ----
    gross_all: dict[str, Decimal] = defaultdict(lambda: ZERO)
    returns_all: dict[str, Decimal] = defaultdict(lambda: ZERO)
    net_all: dict[str, Decimal] = defaultdict(lambda: ZERO)
    for p in used:
        cur = p.currency
        if p.amount > 0:
            gross_all[cur] += p.amount
        elif p.amount < 0:
            returns_all[cur] += p.amount
        net_all[cur] += p.amount

    # ---- агрегаты по валютам ----
    currencies = sorted(
        {r.invoice.currency for r in results}
        | set(gross_all)
        | set(returns_all)
        | {p.currency for p, _, _ in unallocated}
    )

    currency_totals: dict[str, dict] = {}
    for cur in currencies:
        act = [r for r in active if r.invoice.currency == cur]
        inv_total = sum((r.invoice.amount for r in act), ZERO)
        applied_total = sum((r.applied for r in act), ZERO)
        overpayment_total = sum((r.overpayment for r in act), ZERO)
        ar_balance = sum((r.balance for r in act), ZERO)
        overdue_balance = sum((r.balance for r in act if r.overdue), ZERO)
        unapplied_total = sum((p.amount for p, _, _ in unallocated if p.currency == cur), ZERO)
        currency_totals[cur] = {
            "gross_payments": format(gross_all[cur], ".2f"),
            "returns": format(returns_all[cur], ".2f"),
            "net_payments": format(net_all[cur], ".2f"),
            "applied": format(applied_total, ".2f"),
            "overpayment": format(overpayment_total, ".2f"),
            "unapplied": format(unapplied_total, ".2f"),
            "active_invoice_total": format(inv_total, ".2f"),
            "ar_balance": format(ar_balance, ".2f"),
            "overdue_balance": format(overdue_balance, ".2f"),
            "overdue_invoice_count": sum(1 for r in act if r.overdue),
            "active_invoices_count": len(act),
            "cancelled_invoice_total": format(sum((r.invoice.amount for r in cancelled if r.invoice.currency == cur), ZERO), ".2f"),
            "cancelled_invoices_count": sum(1 for r in cancelled if r.invoice.currency == cur),
        }

    # ---- по покупателям ----
    per_customer: dict[str, dict] = {}
    all_customers = sorted(
        {r.invoice.customer for r in results}
        | {p.customer for p in used}
    )
    for cust in all_customers:
        cust_results = [r for r in results if r.invoice.customer == cust]
        cust_active = [r for r in cust_results if r.invoice.status == "ACTIVE"]
        cust_payments = [p for p in used if p.customer == cust]
        unallocated_ids = {id(p) for p, _, _ in unallocated}
        unapplied_pay = [p for p in cust_payments if id(p) in unallocated_ids]
        cust_block: dict[str, dict] = {}
        for cur in sorted(
            {r.invoice.currency for r in cust_active}
            | {p.currency for p in cust_payments}
        ):
            inv_list = [r for r in cust_active if r.invoice.currency == cur]
            inv_amounts = sum((r.invoice.amount for r in inv_list), ZERO)
            inv_applied = sum((r.applied for r in inv_list), ZERO)
            inv_balance = sum((r.balance for r in inv_list), ZERO)
            inv_overpay = sum((r.overpayment for r in inv_list), ZERO)
            inv_overdue = sum((r.balance for r in inv_list if r.overdue), ZERO)
            gross_pay = sum((p.amount for p in cust_payments if p.currency == cur and p.amount > 0), ZERO)
            net_pay = sum((p.amount for p in cust_payments if p.currency == cur), ZERO)
            unapplied_pay_list = [
                {"payment_id": p.payment_id, "date": p.paid_date.isoformat() if p.paid_date else "",
                 "amount": format(p.amount, ".2f"), "invoice_id": p.invoice_id,
                 "reason": next((r for (_pp, r, _d) in unallocated if _pp is p), "")}
                for p in unapplied_pay if p.currency == cur
            ]
            cust_block[cur] = {
                "invoiced": format(inv_amounts, ".2f"),
                "gross_payments": format(gross_pay, ".2f"),
                "net_payments": format(net_pay, ".2f"),
                "applied": format(inv_applied, ".2f"),
                "balance": format(inv_balance, ".2f"),
                "overpayment": format(inv_overpay, ".2f"),
                "overdue_balance": format(inv_overdue, ".2f"),
                "unapplied_total": format(sum((p.amount for p in unapplied_pay if p.currency == cur), ZERO), ".2f"),
                "unapplied_payments": unapplied_pay_list,
            }
        per_customer[cust] = {"currencies": cust_block}

    # ---- контрольные суммы ----
    checks: dict[str, dict] = {}
    for cur in currencies:
        act = [r for r in active if r.invoice.currency == cur]
        act_invoice_total = sum((r.invoice.amount for r in act), ZERO)
        net_cur = net_all[cur]
        applied_cur = sum((r.applied for r in act), ZERO)
        overpayment_cur = sum((r.overpayment for r in act), ZERO)
        ar_balance_cur = sum((r.balance for r in act), ZERO)
        unapplied_cur = sum((p.amount for p, _, _ in unallocated if p.currency == cur), ZERO)
        checks[cur] = {
            "active_invoice_total": format(act_invoice_total, ".2f"),
            "gross_payments": format(gross_all[cur], ".2f"),
            "returns": format(returns_all[cur], ".2f"),
            "net_payments": format(net_cur, ".2f"),
            "applied": format(applied_cur, ".2f"),
            "overpayment": format(overpayment_cur, ".2f"),
            "unapplied": format(unapplied_cur, ".2f"),
            "ar_balance": format(ar_balance_cur, ".2f"),
            "invoices_equal_applied_plus_balance": act_invoice_total == applied_cur + ar_balance_cur,
            "net_equal_applied_overpayment_unapplied": net_cur == applied_cur + overpayment_cur + unapplied_cur,
        }
    all_checks_pass = all(
        v["invoices_equal_applied_plus_balance"] and v["net_equal_applied_overpayment_unapplied"]
        for v in checks.values()
    )

    # ---- counts ----
    counts = {
        "invoices_total": len(invoices_raw),
        "invoices_valid": len(invoices_valid),
        "invoices_active": len(active),
        "invoices_cancelled": len(cancelled),
        "payments_raw": len(payments_raw),
        "payments_used": len(used),
        "payments_conflict_ids": sum(1 for e in exceptions if e.exception_type == "conflicting_payment_id"),
        "duplicate_operations": sum(1 for e in exceptions if e.exception_type == "duplicate_operation"),
        "payments_unapplied": len(unallocated),
        "exceptions_total": len(exceptions),
    }

    summary = {
        "as_of_date": as_of.isoformat(),
        "inputs": {"invoices": os.path.basename(invoices_path), "payments": os.path.basename(payments_path)},
        "currency_totals": currency_totals,
        "per_customer": per_customer,
        "counts": counts,
        "checks": checks,
        "all_checks_pass": all_checks_pass,
        "exceptions_by_type": _exceptions_by_type(exceptions),
    }

    # ---- сохранение результатов ----
    out_dir = out_dir or "."
    os.makedirs(out_dir, exist_ok=True)

    summary_path = os.path.join(out_dir, "summary.json")
    exceptions_path = os.path.join(out_dir, "exceptions.csv")
    reconciliation_path = os.path.join(out_dir, "reconciliation.csv")

    with open(reconciliation_path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f, lineterminator="\n")
        w.writerow([
            "invoice_id", "customer", "currency", "amount", "status", "due_date",
            "overdue", "gross_payments", "net_payments", "applied", "overpayment",
            "balance", "note",
        ])
        for r in results:
            inv = r.invoice
            w.writerow([
                inv.invoice_id,
                inv.customer,
                inv.currency,
                format(inv.amount, ".2f") if inv.amount is not None else "",
                inv.status,
                inv.due_date.isoformat() if inv.due_date else "",
                "YES" if r.overdue else "",
                format(r.gross_payments, ".2f"),
                format(r.net_payments, ".2f"),
                format(r.applied, ".2f"),
                format(r.overpayment, ".2f"),
                format(r.balance, ".2f"),
                r.note,
            ])

    with open(exceptions_path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f, lineterminator="\n")
        w.writerow(["exception_type", "severity", "source", "detail", "recommended_action"])
        for e in exceptions:
            w.writerow([e.exception_type, e.severity, e.source, e.detail, e.recommended_action])

    with open(summary_path, "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2, sort_keys=True)
        f.write("\n")

    return {
        "summary": summary,
        "results": results,
        "exceptions": exceptions,
        "unallocated": unallocated,
        "used": used,
        "summary_path": summary_path,
        "exceptions_path": exceptions_path,
        "reconciliation_path": reconciliation_path,
    }


def _exceptions_by_type(exceptions):
    by_type = {}
    for e in exceptions:
        by_type[e.exception_type] = by_type.get(e.exception_type, 0) + 1
    return dict(sorted(by_type.items()))


# ───────────────────────────────────────────────────────────────────────────
# CLI
# ───────────────────────────────────────────────────────────────────────────

def main(argv=None):
    parser = argparse.ArgumentParser(
        description="Сверка выставленных счетов с банковскими платежами (без сторонних библиотек)."
    )
    parser.add_argument("invoices_csv", help="CSV-файл реестра счетов")
    parser.add_argument("payments_csv", help="CSV-файл банковских операций")
    parser.add_argument("as_of_date", help="дата сверки в формате YYYY-MM-DD")
    parser.add_argument("--output-dir", default=".", help="каталог для результатов (по умолчанию — текущий)")
    args = parser.parse_args(argv)

    as_of = parse_iso_date(args.as_of_date)
    if as_of is None:
        print(f"Ошибка: дата сверки '{args.as_of_date}' некорректна. Ожидается формат YYYY-MM-DD.", file=sys.stderr)
        return 2

    out = run(args.invoices_csv, args.payments_csv, as_of, args.output_dir)

    s = out["summary"]
    print(f"Сверка выполнена. Дата сверки: {s['as_of_date']}")
    print(f"  счетов: {s['counts']['invoices_total']} (действующих: {s['counts']['invoices_active']}, отменено: {s['counts']['invoices_cancelled']})")
    print(f"  платежей: {s['counts']['payments_raw']} (учтено: {s['counts']['payments_used']})")
    for cur, t in s["currency_totals"].items():
        print(f"  {cur}: чистые поступления {t['net_payments']} | зачтено {t['applied']} | "
              f"переплата {t['overpayment']} | не распределено {t['unapplied']} | "
              f"дебиторка {t['ar_balance']} (просрочено {t['overdue_balance']})")
    print(f"  расхождений: {s['counts']['exceptions_total']} (ошибок: {sum(1 for e in out['exceptions'] if e.severity == 'error')})")
    print(f"  контрольные суммы: {'OK' if s['all_checks_pass'] else 'НЕ СОШЛИСЬ'}")
    print(f"Результаты: {out['reconciliation_path']}, {out['exceptions_path']}, {out['summary_path']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
