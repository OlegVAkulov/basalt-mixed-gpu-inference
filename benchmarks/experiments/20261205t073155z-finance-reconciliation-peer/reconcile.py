#!/usr/bin/env python3
"""
reconcile.py — автоматизированная сверка взаиморасчётов покупателей.

Сверяет реестр выставленных счетов (invoices.csv) с поступившими банковскими
операциями (payments.csv) по состоянию на указанную дату сверки. Выявляет
расхождения и формирует детализированный результат.

Использование:
    python reconcile.py INVOICES_CSV PAYMENTS_CSV AS_OF_DATE [--outdir DIR]

Аргументы:
    INVOICES_CSV  путь к реестру счетов (CSV, см. README.md)
    PAYMENTS_CSV  путь к банковским операциям (CSV, см. README.md)
    AS_OF_DATE    дата сверки в формате ГГГГ-ММ-ДД (YYYY-MM-DD)
    --outdir DIR  каталог для результатов (по умолчанию — каталог реестра)

Правила обработки (подробнее — в README.md):
    * операции после даты сверки не участвуют в расчётах;
    * полностью идентичные операции с одинаковым идентификатором учитываются
      один раз;
    * конфликтующие операции с одним идентификатором исключаются из
      автоматического учёта по всем записям идентификатора;
    * отрицательная сумма — возврат денежных средств по указанному счёту;
    * отменённые счета не формируют дебиторскую задолженность;
    * платёж зачитывается только при совпадении покупателя, валюты и
      номера действующего счёта;
    * платежи без номера счёта автоматически не распределяются;
    * переплаты учитываются отдельно и не погашают другие счета;
    * просрочка — срок оплаты строго меньше даты сверки;
    * разные валюты не суммируются и не пересчитываются без курса.

Зависимости: только стандартная библиотека Python 3.x (Decimal для точной
десятичной арифметики). Исходные файлы никогда не изменяются.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import re
import sys
from dataclasses import dataclass, field
from datetime import date, datetime
from decimal import Decimal, InvalidOperation
from pathlib import Path
from typing import Dict, List, Optional, Tuple

PROGRAM_NAME = "reconcile.py"
PROGRAM_VERSION = "1.0.0"

RECONCILIATION_FILENAME = "reconciliation.csv"
EXCEPTIONS_FILENAME = "exceptions.csv"
SUMMARY_FILENAME = "summary.json"

INACTIVE_STATUSES = {"CANCELLED", "CANCELED", "CANCEL", "VOID", "ANNULLED"}
ALLOWED_CURRENCY = re.compile(r"[A-Z]{3}")
AMOUNT_RE = re.compile(r"-?\d+(\.\d+)?")


# ---------------------------------------------------------------------------
# Модели
# ---------------------------------------------------------------------------

@dataclass
class Invoice:
    invoice_id: str
    customer: str
    currency: str
    amount: Decimal
    due_date: Optional[date]
    status: str
    row_index: int
    notes: List[str] = field(default_factory=list)

    @property
    def is_cancelled(self) -> bool:
        return self.status in INACTIVE_STATUSES


@dataclass
class Payment:
    payment_id: str
    date: date
    customer: str
    currency: str
    amount: Decimal
    invoice_id: str  # '' если не указан
    row_index: int


@dataclass
class ExceptionRecord:
    type: str
    severity: str  # critical | high | medium | low
    source_type: str  # invoice | payment
    source_id: str
    currency: str
    amount: Optional[Decimal]
    message: str
    recommended_action: str
    row_index: int = 0

    def sort_key(self):
        return (0 if self.source_type == "invoice" else 1, self.row_index, self.type)

    def to_dict(self) -> dict:
        return {
            "type": self.type,
            "severity": self.severity,
            "source_type": self.source_type,
            "source_id": self.source_id,
            "currency": self.currency,
            "amount": None if self.amount is None else str(self.amount),
            "message": self.message,
            "recommended_action": self.recommended_action,
        }


@dataclass
class InvoiceResult:
    invoice: Invoice
    net_payments: Decimal = Decimal("0")
    applied_payments: Decimal = Decimal("0")
    overpayment: Decimal = Decimal("0")
    receivable: Decimal = Decimal("0")
    payments_count: int = 0
    is_overdue: bool = False
    overdue_amount: Decimal = Decimal("0")
    notes: List[str] = field(default_factory=list)


# ---------------------------------------------------------------------------
# Парсеры / валидация
# ---------------------------------------------------------------------------

def parse_amount(raw) -> Tuple[Optional[Decimal], Optional[str]]:
    if raw is None:
        return None, "сумма отсутствует"
    s = str(raw).strip()
    if not s:
        return None, "сумма отсутствует"
    s = s.replace(" ", "").replace("_", "")
    if not AMOUNT_RE.fullmatch(s):
        return None, f"некорректная сумма: {s!r}"
    try:
        v = Decimal(s)
    except InvalidOperation:
        return None, f"некорректная сумма: {s!r}"
    if v.is_nan() or v.is_infinite():
        return None, f"некорректная сумма: {s!r}"
    return v, None


def parse_date(raw) -> Tuple[Optional[date], Optional[str]]:
    if raw is None:
        return None, "дата отсутствует"
    s = str(raw).strip()
    if not s:
        return None, "дата отсутствует"
    try:
        return datetime.strptime(s, "%Y-%m-%d").date(), None
    except ValueError:
        return None, f"некорректная дата: {s!r}"


def normalize_text(raw, field_name: str) -> Tuple[Optional[str], Optional[str]]:
    if raw is None:
        return None, f"{field_name} отсутствует"
    s = str(raw).strip()
    if not s:
        return None, f"{field_name} отсутствует"
    return s, None


def parse_currency(raw) -> Tuple[Optional[str], Optional[str]]:
    s, err = normalize_text(raw, "валюта")
    if err:
        return None, err
    s = s.upper()
    if not ALLOWED_CURRENCY.fullmatch(s):
        return None, f"некорректная валюта: {s!r}"
    return s, None


def parse_as_of(raw: str) -> date:
    try:
        return datetime.strptime(raw, "%Y-%m-%d").date()
    except ValueError:
        raise ValueError(f"дата сверки {raw!r} не соответствует формату ГГГГ-ММ-ДД")


def read_csv_rows(path: Path) -> Tuple[List[dict], List[str]]:
    """
    Читает CSV. Возвращает список строк (dict с ключами заголовков) и
    список предупреждений (list[str]).
    """
    if not path.exists():
        raise FileNotFoundError(str(path))
    if not path.is_file():
        raise ValueError(f"не файл: {path}")

    rows: List[dict] = []
    warnings: List[str] = []

    with open(path, "r", encoding="utf-8-sig", newline="") as fh:
        reader = csv.DictReader(fh)
        if reader.fieldnames is None or not any(str(h).strip() for h in reader.fieldnames):
            raise ValueError(f"CSV не содержит заголовка: {path}")

        for idx, row in enumerate(reader):
            row_index = idx + 2  # 1-based + строку заголовка
            if row is None:
                continue
            if all(v is None or str(v).strip() == "" for v in row.values()):
                continue  # пропускаем полностью пустые строки
            if None in row:
                warnings.append(
                    f"строка {row_index}: больше колонок, чем в заголовке — содержимое отброшено"
                )
            normalized = {}
            for k, v in row.items():
                if k is None:
                    continue
                header = str(k).strip()
                if header not in normalized:  # повторный заголовок: сохраняется первый
                    normalized[header] = v
            rows.append({"row_index": row_index, "data": normalized})

    return rows, warnings


# ---------------------------------------------------------------------------
# Загрузка счетов
# ---------------------------------------------------------------------------

def load_invoices(path: Path) -> Tuple[List[Invoice], List[ExceptionRecord], int]:
    rows, _warnings = read_csv_rows(path)
    exceptions: List[ExceptionRecord] = []
    invoices: List[Invoice] = []
    seen_ids: Dict[str, int] = {}

    for r in rows:
        row = r["data"]
        row_index = r["row_index"]
        invoice_id_raw = str(row.get("invoice_id") or "").strip()
        invoice_key = invoice_id_raw if invoice_id_raw else f"<строка {row_index}>"

        hard_errors: List[str] = []
        warnings: List[str] = []

        customer, err_customer = normalize_text(row.get("customer"), "покупатель")
        if err_customer:
            hard_errors.append(err_customer)
        currency, err_currency = parse_currency(row.get("currency"))
        if err_currency:
            hard_errors.append(err_currency)
        amount, err_amount = parse_amount(row.get("amount"))
        if err_amount:
            hard_errors.append(err_amount)
        due_date, err_due = parse_date(row.get("due_date"))
        if err_due:
            warnings.append(err_due)

        status_raw = str(row.get("status") or "").strip()
        status_norm = status_raw.upper()
        if not status_norm:
            warnings.append("статус отсутствует — счёт считается действующим")
            status_norm = "ACTIVE"
        elif status_norm in INACTIVE_STATUSES:
            status_norm = "CANCELLED"
        elif status_norm == "ACTIVE":
            status_norm = "ACTIVE"
        else:
            warnings.append(f"неизвестный статус {status_raw!r} — счёт считается действующим")
            status_norm = "ACTIVE"

        if not invoice_id_raw:
            hard_errors.append("отсутствует invoice_id")

        if hard_errors:
            exceptions.append(ExceptionRecord(
                type="invalid_invoice",
                severity="high",
                source_type="invoice",
                source_id=invoice_key,
                currency=currency or "",
                amount=amount,
                message="; ".join(hard_errors),
                recommended_action="Исправить счёт в реестре / внести данные заново и перезапустить сверку",
                row_index=row_index,
            ))
            continue

        if invoice_id_raw in seen_ids:
            exceptions.append(ExceptionRecord(
                type="duplicate_invoice_id",
                severity="high",
                source_type="invoice",
                source_id=invoice_id_raw,
                currency=currency,
                amount=amount,
                message=f"дублирующийся invoice_id — сохранена первая запись (строка {seen_ids[invoice_id_raw]})",
                recommended_action="Проверить реестр и удалить дубликат",
                row_index=row_index,
            ))
            continue
        seen_ids[invoice_id_raw] = row_index

        inv = Invoice(
            invoice_id=invoice_id_raw,
            customer=customer,
            currency=currency,
            amount=amount,
            due_date=due_date,
            status=status_norm,
            row_index=row_index,
            notes=warnings,
        )
        invoices.append(inv)
        if warnings:
            exceptions.append(ExceptionRecord(
                type="warning",
                severity="low",
                source_type="invoice",
                source_id=invoice_id_raw,
                currency=currency,
                amount=amount,
                message="; ".join(warnings),
                recommended_action="Проверить данные счёта",
                row_index=row_index,
            ))

    return invoices, exceptions, len(rows)


# ---------------------------------------------------------------------------
# Загрузка платежей
# ---------------------------------------------------------------------------

def load_payments(path: Path) -> Tuple[List[Payment], List[ExceptionRecord], int]:
    rows, _warnings = read_csv_rows(path)

    payments: List[Payment] = []
    exceptions: List[ExceptionRecord] = []

    for r in rows:
        row = r["data"]
        row_index = r["row_index"]
        payment_id_raw = str(row.get("payment_id") or "").strip()
        payment_key = payment_id_raw if payment_id_raw else f"<строка {row_index}>"

        hard_errors: List[str] = []

        if not payment_id_raw:
            hard_errors.append("отсутствует payment_id")

        p_date, err_date = parse_date(row.get("date"))
        if err_date:
            hard_errors.append(err_date)

        customer, err_customer = normalize_text(row.get("customer"), "покупатель")
        if err_customer:
            hard_errors.append(err_customer)

        currency, err_currency = parse_currency(row.get("currency"))
        if err_currency:
            hard_errors.append(err_currency)

        amount, err_amount = parse_amount(row.get("amount"))
        if err_amount:
            hard_errors.append(err_amount)

        invoice_id = str(row.get("invoice_id") or "").strip()

        if hard_errors:
            exceptions.append(ExceptionRecord(
                type="invalid_payment",
                severity="high",
                source_type="payment",
                source_id=payment_key,
                currency=currency or "",
                amount=amount,
                message="; ".join(hard_errors),
                recommended_action="Исправить операцию / внести данные корректно и перезапустить сверку",
                row_index=row_index,
            ))
            continue

        payments.append(Payment(
            payment_id=payment_id_raw,
            date=p_date,
            customer=customer,
            currency=currency,
            amount=amount,
            invoice_id=invoice_id,
            row_index=row_index,
        ))

    return payments, exceptions, len(rows)


# ---------------------------------------------------------------------------
# Дубликаты / конфликты / фильтрация по дате сверки
# ---------------------------------------------------------------------------

def deduplicate_and_filter(
    payments: List[Payment],
    as_of: date,
) -> Tuple[List[Payment], List[ExceptionRecord], int, int, int]:
    """
    Группирует платежи по payment_id.

    * идентичные записи одного идентификатора — учитываются один раз;
    * конфликтующие записи одного идентификатора — все исключаются;
    * операции после даты сверки — исключаются.

    Возвращает (retained, exceptions, duplicates_count, conflicts_count, after_cutoff_count).
    """
    exceptions: List[ExceptionRecord] = []
    duplicates_count = 0
    conflicts_count = 0

    groups: Dict[str, List[Payment]] = {}
    for p in payments:
        groups.setdefault(p.payment_id, []).append(p)

    retained: List[Payment] = []
    for pid, group in groups.items():
        first = group[0]
        identical = all(
            (p.date, p.customer, p.currency, p.amount, p.invoice_id) ==
            (first.date, first.customer, first.currency, first.amount, first.invoice_id)
            for p in group[1:]
        )

        if identical:
            duplicates_count += len(group) - 1
            for p in group[1:]:
                exceptions.append(ExceptionRecord(
                    type="duplicate",
                    severity="low",
                    source_type="payment",
                    source_id=pid,
                    currency=p.currency,
                    amount=p.amount,
                    message=f"идентичная дублирующая операция (строка {p.row_index}) — учтена один раз",
                    recommended_action="Удалить дубликаты из реестра",
                    row_index=p.row_index,
                ))
            retained.append(first)
        else:
            conflicts_count += 1
            conflict_rows = ", ".join(str(p.row_index) for p in group)
            exceptions.append(ExceptionRecord(
                type="conflict",
                severity="high",
                source_type="payment",
                source_id=pid,
                currency=first.currency,
                amount=first.amount,
                message=f"конфликтующие операции с одним id {pid} (строки: {conflict_rows}) — исключены из автоматического учёта",
                recommended_action="Проверить данные и решить в финансовой службе; при уточнении данных перезапустить сверку",
                row_index=first.row_index,
            ))

    final: List[Payment] = []
    after_cutoff_count = 0
    for p in retained:
        if p.date > as_of:
            after_cutoff_count += 1
            exceptions.append(ExceptionRecord(
                type="after_cutoff",
                severity="low",
                source_type="payment",
                source_id=p.payment_id,
                currency=p.currency,
                amount=p.amount,
                message=f"операция после даты сверки ({p.date.isoformat()} > {as_of.isoformat()}) — исключена",
                recommended_action="Не менять; перепроверить при следующей сверке",
                row_index=p.row_index,
            ))
            continue
        final.append(p)

    return final, exceptions, duplicates_count, conflicts_count, after_cutoff_count


# ---------------------------------------------------------------------------
# Основная обработка
# ---------------------------------------------------------------------------

def process(
    invoices: List[Invoice],
    payments: List[Payment],
    as_of: date,
) -> Tuple[List[InvoiceResult], List[ExceptionRecord], List[Payment]]:
    """
    Сводит действующие счета с зачтёнными платежами.

    Возвращает (results, exceptions, unapplied_payments).
    """
    invoice_by_id: Dict[str, Invoice] = {inv.invoice_id: inv for inv in invoices}

    paid_by_invoice: Dict[str, List[Payment]] = {inv.invoice_id: [] for inv in invoices if not inv.is_cancelled}
    unapplied: List[Tuple[Payment, str, str, str]] = []

    for p in payments:
        if not p.invoice_id:
            unapplied.append((p, "missing_invoice_id",
                              "платёж без номера счёта — нельзя распределить автоматически",
                              "Проверить поступление и внести номер счёта или вручную распределить"))
            continue
        target = invoice_by_id.get(p.invoice_id)
        if target is None:
            unapplied.append((p, "unknown_invoice",
                              f"счёт {p.invoice_id} не найден в реестре",
                              "Проверить номер счёта в данных"))
            continue
        if target.is_cancelled:
            unapplied.append((p, "cancelled_invoice",
                              f"счёт {target.invoice_id} отменён — платёж не зачитывается",
                              "Проверить отражение отмены счёта и возврат/корректировку операции"))
            continue
        if target.customer != p.customer:
            unapplied.append((p, "customer_mismatch",
                              f"покупатель платежа ({p.customer}) не совпадает с покупателем счёта ({target.customer})",
                              "Проверить данные платежа и реестра, а также договор"))
            continue
        if target.currency != p.currency:
            unapplied.append((p, "currency_mismatch",
                              f"валюта платежа ({p.currency}) не совпадает с валютой счёта ({target.currency})",
                              "Проверить код валюты и банковский документ"))
            continue
        if target.amount < 0:
            unapplied.append((p, "negative_invoice_amount",
                              f"счёт {target.invoice_id} имеет отрицательную сумму — не формирует задолженность и не зачитывается",
                              "Исправить сумму счёта"))
            continue
        paid_by_invoice[target.invoice_id].append(p)

    results: List[InvoiceResult] = []
    exceptions: List[ExceptionRecord] = []
    unapplied_payments: List[Payment] = []

    for p, category, message, action in unapplied:
        severity = "high" if category in ("unknown_invoice", "customer_mismatch", "currency_mismatch") else "medium"
        exceptions.append(ExceptionRecord(
            type=category,
            severity=severity,
            source_type="payment",
            source_id=p.payment_id,
            currency=p.currency,
            amount=p.amount,
            message=message,
            recommended_action=action,
            row_index=p.row_index,
        ))
        unapplied_payments.append(p)

    for inv in invoices:
        if inv.is_cancelled:
            results.append(InvoiceResult(
                invoice=inv,
                net_payments=Decimal("0"),
                applied_payments=Decimal("0"),
                overpayment=Decimal("0"),
                receivable=Decimal("0"),
                payments_count=0,
                is_overdue=False,
                overdue_amount=Decimal("0"),
                notes=["счёт отменён — не формирует дебиторскую задолженность"],
            ))
            continue

        if inv.amount < 0:
            exceptions.append(ExceptionRecord(
                type="negative_invoice_amount",
                severity="medium",
                source_type="invoice",
                source_id=inv.invoice_id,
                currency=inv.currency,
                amount=inv.amount,
                message="счёт имеет отрицательную сумму — не формирует задолженность и не зачитывается",
                recommended_action="Исправить сумму счёта вручную",
                row_index=inv.row_index,
            ))
            results.append(InvoiceResult(
                invoice=inv,
                net_payments=Decimal("0"),
                applied_payments=Decimal("0"),
                overpayment=Decimal("0"),
                receivable=Decimal("0"),
                payments_count=0,
                is_overdue=False,
                overdue_amount=Decimal("0"),
                notes=["отрицательная сумма — счёт не формирует дебиторскую задолженность"],
            ))
            continue

        matched = paid_by_invoice.get(inv.invoice_id, [])
        net = sum((p.amount for p in matched), Decimal("0"))
        amount = inv.amount
        overpayment = max(Decimal("0"), net - amount)
        applied = min(net, amount) if net > 0 else net
        receivable = amount - applied

        is_overdue = False
        overdue_amount = Decimal("0")
        if inv.due_date is not None and inv.due_date < as_of and receivable > 0:
            is_overdue = True
            overdue_amount = receivable

        notes = list(inv.notes)
        if net < 0:
            exceptions.append(ExceptionRecord(
                type="refund_exceeds_payments",
                severity="medium",
                source_type="invoice",
                source_id=inv.invoice_id,
                currency=inv.currency,
                amount=net,
                message=f"возвраты превышают оплаты по счёту (суммарно {net}) — задолженность увеличена",
                recommended_action="Проверить возвраты и согласовать с клиентом",
                row_index=inv.row_index,
            ))
            notes.append(f"возвраты превышают оплаты ({net})")
        if overpayment > 0:
            exceptions.append(ExceptionRecord(
                type="overpayment",
                severity="medium",
                source_type="invoice",
                source_id=inv.invoice_id,
                currency=inv.currency,
                amount=overpayment,
                message=f"переплата на сумму {overpayment}",
                recommended_action="Оформить возврат излишней суммы; не списывать со других счетов автоматически",
                row_index=inv.row_index,
            ))
            notes.append(f"переплата {overpayment}")
        if is_overdue:
            notes.append("просрочено")
        if not matched and receivable > 0:
            notes.append("нет поступлений")

        results.append(InvoiceResult(
            invoice=inv,
            net_payments=net,
            applied_payments=applied,
            overpayment=overpayment,
            receivable=receivable,
            payments_count=len(matched),
            is_overdue=is_overdue,
            overdue_amount=overdue_amount,
            notes=notes,
        ))

    return results, exceptions, unapplied_payments


# ---------------------------------------------------------------------------
# Итоговые показатели и контрольные суммы
# ---------------------------------------------------------------------------

def compute_summary(
    invoices: List[Invoice],
    payments_retained: List[Payment],
    results: List[InvoiceResult],
    exceptions: List[ExceptionRecord],
    as_of: date,
    duplicates_count: int,
    conflicts_count: int,
    after_cutoff_count: int,
    invoice_count_total: int,
    payment_count_total: int,
    unapplied_payments: List[Payment],
) -> dict:
    active = [r for r in results if not r.invoice.is_cancelled and r.invoice.amount >= 0]

    currencies = sorted({r.invoice.currency for r in results} | {p.currency for p in payments_retained})

    by_currency: Dict[str, dict] = {}
    for cur in currencies:
        cur_invoices = [r for r in active if r.invoice.currency == cur]
        cur_payments = [p for p in payments_retained if p.currency == cur]
        cur_unapplied = [p for p in unapplied_payments if p.currency == cur]

        invoice_total = sum((r.invoice.amount for r in cur_invoices), Decimal("0"))
        applied_total = sum((r.applied_payments for r in cur_invoices), Decimal("0"))
        receivable_total = sum((r.receivable for r in cur_invoices), Decimal("0"))
        overdue_total = sum((r.overdue_amount for r in cur_invoices), Decimal("0"))
        overpayment_total = sum((r.overpayment for r in cur_invoices), Decimal("0"))

        gross = sum((p.amount for p in cur_payments if p.amount > 0), Decimal("0"))
        refunds = sum((p.amount for p in cur_payments if p.amount < 0), Decimal("0"))
        net_receipts = sum((p.amount for p in cur_payments), Decimal("0"))
        unapplied_net = sum((p.amount for p in cur_unapplied), Decimal("0"))

        diff_1 = invoice_total - (applied_total + receivable_total)
        diff_2 = net_receipts - (applied_total + overpayment_total + unapplied_net)

        by_currency[cur] = {
            "invoice_total": str(invoice_total),
            "receipts_gross": str(gross),
            "receipts_refunds": str(refunds),
            "receipts_net": str(net_receipts),
            "applied": str(applied_total),
            "receivable": str(receivable_total),
            "overdue": str(overdue_total),
            "overpayment": str(overpayment_total),
            "unapplied": str(unapplied_net),
            "identity_invoice_vs_applied_receivable": diff_1 == 0,
            "identity_net_vs_applied_overpayment_unapplied": diff_2 == 0,
            "identity_invoice_vs_applied_receivable_diff": str(diff_1),
            "identity_net_vs_applied_overpayment_unapplied_diff": str(diff_2),
        }

    # по покупателям
    customer_totals: Dict[str, dict] = {}
    for inv_result in active:
        cust = inv_result.invoice.customer
        cur = inv_result.invoice.currency
        entry = customer_totals.setdefault(cust, {})
        cur_entry = entry.setdefault(cur, {
            "invoice_total": Decimal("0"),
            "applied": Decimal("0"),
            "receivable": Decimal("0"),
            "overdue": Decimal("0"),
            "overpayment": Decimal("0"),
            "invoices_count": 0,
        })
        cur_entry["invoice_total"] += inv_result.invoice.amount
        cur_entry["applied"] += inv_result.applied_payments
        cur_entry["receivable"] += inv_result.receivable
        cur_entry["overdue"] += inv_result.overdue_amount
        cur_entry["overpayment"] += inv_result.overpayment
        cur_entry["invoices_count"] += 1

    customer_totals_json: Dict[str, dict] = {}
    for cust, cur_dict in customer_totals.items():
        customer_totals_json[cust] = {}
        for cur, v in cur_dict.items():
            customer_totals_json[cust][cur] = {
                "invoice_total": str(v["invoice_total"]),
                "applied": str(v["applied"]),
                "receivable": str(v["receivable"]),
                "overdue": str(v["overdue"]),
                "overpayment": str(v["overpayment"]),
                "invoices_count": v["invoices_count"],
            }

    by_type: Dict[str, int] = {}
    by_severity: Dict[str, int] = {}
    for e in exceptions:
        by_type[e.type] = by_type.get(e.type, 0) + 1
        by_severity[e.severity] = by_severity.get(e.severity, 0) + 1

    result_ok = all(
        v["identity_invoice_vs_applied_receivable"] and v["identity_net_vs_applied_overpayment_unapplied"]
        for v in by_currency.values()
    )

    return {
        "program": {"name": PROGRAM_NAME, "version": PROGRAM_VERSION},
        "as_of_date": as_of.isoformat(),
        "inputs": {},  # заполняется в main
        "counts": {
            "invoices_total": invoice_count_total,
            "invoices_active": len(active),
            "invoices_cancelled": sum(1 for r in results if r.invoice.is_cancelled),
            "payments_total": payment_count_total,
            "payments_retained": len(payments_retained),
            "payments_duplicates": duplicates_count,
            "payments_conflicts": conflicts_count,
            "payments_after_cutoff": after_cutoff_count,
        },
        "totals_by_currency": by_currency,
        "customer_totals": customer_totals_json,
        "exceptions": {
            "total": len(exceptions),
            "by_type": by_type,
            "by_severity": by_severity,
        },
        "result_ok": result_ok,
    }


# ---------------------------------------------------------------------------
# Выходные файлы
# ---------------------------------------------------------------------------

def write_reconciliation_csv(path: Path, results: List[InvoiceResult]) -> None:
    with open(path, "w", encoding="utf-8", newline="") as fh:
        writer = csv.writer(fh, delimiter=",")
        writer.writerow([
            "invoice_id", "customer", "currency", "status", "amount", "due_date",
            "net_payments", "applied_payments", "overpayment", "receivable",
            "is_overdue", "overdue_amount", "payments_count", "notes",
        ])
        for r in results:
            inv = r.invoice
            writer.writerow([
                inv.invoice_id,
                inv.customer,
                inv.currency,
                "CANCELLED" if inv.is_cancelled else "ACTIVE",
                str(inv.amount),
                inv.due_date.isoformat() if inv.due_date else "",
                str(r.net_payments),
                str(r.applied_payments),
                str(r.overpayment),
                str(r.receivable),
                "YES" if r.is_overdue else "NO",
                str(r.overdue_amount),
                r.payments_count,
                "; ".join(r.notes),
            ])


def write_exceptions_csv(path: Path, exceptions: List[ExceptionRecord]) -> None:
    with open(path, "w", encoding="utf-8", newline="") as fh:
        writer = csv.writer(fh, delimiter=",")
        writer.writerow(["type", "severity", "source_type", "source_id", "currency",
                         "amount", "message", "recommended_action"])
        for e in sorted(exceptions, key=lambda x: x.sort_key()):
            writer.writerow([
                e.type, e.severity, e.source_type, e.source_id, e.currency,
                "" if e.amount is None else str(e.amount), e.message, e.recommended_action,
            ])


def write_summary_json(path: Path, summary: dict) -> None:
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(summary, fh, ensure_ascii=False, indent=2)


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------

def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Автоматизированная сверка взаиморасчётов покупателей (реестр счетов × банковские операции).",
        epilog="Все суммы учитываются отдельно по валютам; разные валюты не суммируются.",
    )
    p.add_argument("invoices", help="путь к CSV реестра счетов (invoices.csv)")
    p.add_argument("payments", help="путь к CSV банковских операций (payments.csv)")
    p.add_argument("as_of_date", help="дата сверки в формате ГГГГ-ММ-ДД (YYYY-MM-DD)")
    p.add_argument("--outdir", help="каталог для результатов (по умолчанию — каталог реестра)")
    return p


def main(argv: Optional[List[str]] = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    invoices_path = Path(args.invoices)
    payments_path = Path(args.payments)
    if not invoices_path.is_absolute():
        invoices_path = Path.cwd() / invoices_path
    if not payments_path.is_absolute():
        payments_path = Path.cwd() / payments_path

    try:
        as_of = parse_as_of(args.as_of_date)
    except ValueError as e:
        print(f"Ошибка: {e}", file=sys.stderr)
        return 2

    if not invoices_path.exists():
        print(f"Ошибка: файл счетов не найден: {invoices_path}", file=sys.stderr)
        return 2
    if not payments_path.exists():
        print(f"Ошибка: файл операций не найден: {payments_path}", file=sys.stderr)
        return 2

    outdir = Path(args.outdir) if args.outdir else invoices_path.parent
    if not outdir.is_absolute():
        outdir = Path.cwd() / outdir
    outdir.mkdir(parents=True, exist_ok=True)

    try:
        invoices, invoice_exceptions, invoice_rows = load_invoices(invoices_path)
        payments, payment_exceptions, payment_rows = load_payments(payments_path)
    except FileNotFoundError as e:
        print(f"Ошибка: файл не найден: {e}", file=sys.stderr)
        return 2
    except ValueError as e:
        print(f"Ошибка при чтении входных файлов: {e}", file=sys.stderr)
        return 2

    if not invoices:
        print("Ошибка: в файле счетов нет валидных записей", file=sys.stderr)
        return 2

    retained, dedupe_exceptions, duplicates_count, conflicts_count, after_cutoff_count = deduplicate_and_filter(payments, as_of)

    all_exceptions: List[ExceptionRecord] = []
    all_exceptions.extend(invoice_exceptions)
    all_exceptions.extend(payment_exceptions)
    all_exceptions.extend(dedupe_exceptions)

    results, process_exceptions, unapplied_payments = process(invoices, retained, as_of)
    all_exceptions.extend(process_exceptions)

    summary = compute_summary(
        invoices=invoices,
        payments_retained=retained,
        results=results,
        exceptions=all_exceptions,
        as_of=as_of,
        duplicates_count=duplicates_count,
        conflicts_count=conflicts_count,
        after_cutoff_count=after_cutoff_count,
        invoice_count_total=invoice_rows,
        payment_count_total=payment_rows,
        unapplied_payments=unapplied_payments,
    )

    summary["inputs"] = {
        "invoices": {
            "file": invoices_path.name,
            "sha256": sha256_file(invoices_path),
            "rows": invoice_rows,
        },
        "payments": {
            "file": payments_path.name,
            "sha256": sha256_file(payments_path),
            "rows": payment_rows,
        },
    }

    rec_path = outdir / RECONCILIATION_FILENAME
    exc_path = outdir / EXCEPTIONS_FILENAME
    sum_path = outdir / SUMMARY_FILENAME
    write_reconciliation_csv(rec_path, results)
    write_exceptions_csv(exc_path, all_exceptions)
    write_summary_json(sum_path, summary)

    print(f"Сверка завершена (дата сверки: {as_of.isoformat()})")
    print(f"Результаты записаны в: {outdir}")
    print(f"  {RECONCILIATION_FILENAME}: {len(results)} счетов")
    print(f"  {EXCEPTIONS_FILENAME}: {len(all_exceptions)} расхождений")
    print(f"  {SUMMARY_FILENAME}: итоговые показатели")
    for cur, v in summary["totals_by_currency"].items():
        print(f"  {cur}: счета {v['invoice_total']} | поступления нетто {v['receipts_net']} | "
              f"зачтено {v['applied']} | задолженность {v['receivable']} | просрочено {v['overdue']} | "
              f"переплаты {v['overpayment']} | незачтено {v['unapplied']}")
    if not summary["result_ok"]:
        print("  ВНИМАНИЕ: контрольные суммы не сошлись — см. summary.json", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
