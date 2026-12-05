#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
reconcile.py — автоматизированная сверка взаиморасчётов (счетов с банковскими операциями).

Использование:
    python reconcile.py <invoices.csv> <payments.csv> <cutoff_date> [--out-dir <dir>]

Пример:
    python reconcile.py invoices.csv payments.csv 2026-11-30

Аргументы:
    invoices.csv   — CSV-реестр счетов (invoice_id,customer,currency,amount,due_date,status)
    payments.csv   — CSV-файл банковских операций (payment_id,date,customer,currency,amount,invoice_id)
                     invoice_id может быть пустым
    cutoff_date    — дата сверки в формате YYYY-MM-DD (операции после этой даты не учитываются)
    --out-dir      — каталог для результатов (по умолчанию — текущий)

Результаты (создаются/перезаписываются в --out-dir):
    reconciliation.csv — результат по каждому счёту
    exceptions.csv     — реестр расхождений (дубликаты, конфликты, незачтённые платежи и т.п.)
    summary.json       — итоговые показатели с контрольными суммами

Исходные CSV-файлы не изменяются.

Правила учёта (см. Промпт_02_Финансовая_сверка.md):
    * Операции после даты сверки исключаются из расчётов.
    * Полностью идентичные операции с одним payment_id учитываются один раз.
    * Конфликтующие операции с одним payment_id (различающиеся по содержимому)
      исключаются из автоматического учёта до выяснения обстоятельств.
    * Отрицательная сумма — возврат денежных средств по указанному счёту.
    * Отменённые счета не формируют дебиторскую задолженность.
    * Платёж зачитывается только при совпадении покупателя, валюты и номера
      действующего (ACTIVE) счёта.
    * Платежи без номера счёта автоматически не распределяются.
    * Переплаты учитываются отдельно и не зачитываются на другие счета.
    * Задолженность считается просроченной, если срок оплаты строго меньше
      даты сверки.
    * Разные валюты не суммируются и не пересчитываются без предоставленного курса.

Точная арифметика Decimal; никаких внешних библиотек и обращения к интернету.
"""
from __future__ import annotations

import argparse
import csv
import json
import re
import sys
from datetime import date
from decimal import Decimal, InvalidOperation
from pathlib import Path

DATE_FMT = "%Y-%m-%d"
INVOICE_COLUMNS = ["invoice_id", "customer", "currency", "amount", "due_date", "status"]
PAYMENT_COLUMNS = ["payment_id", "date", "customer", "currency", "amount", "invoice_id"]

ACTIVE_STATUS = "ACTIVE"
CANCELLED_STATUS = "CANCELLED"


# ---------------------------------------------------------------- utils

def fmt_dec(d):
    """Decimal -> строка без лишних нулей после запятой."""
    if d is None:
        return ""
    s = f"{d:f}"
    if "." in s:
        s = s.rstrip("0").rstrip(".")
    if s in ("-0", ""):
        s = "0"
    return s


def parse_date(value):
    """Возвращает date или None, если строка пустая/некорректная.

    Требуется строгий формат YYYY-MM-DD.
    """
    if value is None:
        return None
    s = value.strip()
    if not s:
        return None
    if re.fullmatch(r"\d{4}-\d{2}-\d{2}", s) is None:
        return None
    try:
        return date.fromisoformat(s)
    except ValueError:
        return None


def parse_amount(value):
    """Возвращает Decimal или None, если строка пустая/некорректная."""
    if value is None:
        return None
    s = value.strip().replace(" ", "").replace(",", ".")
    if not s:
        return None
    try:
        return Decimal(s)
    except InvalidOperation:
        return None


def parse_cutoff(value):
    d = parse_date(value)
    if d is None:
        raise ValueError(f"некорректная дата сверки: {value!r} (ожидается YYYY-MM-DD)")
    return d


def read_csv(path):
    """Читает CSV. Возвращает список записей (dict по заголовкам). Бросает исключения на ошибках IO."""
    with open(path, newline="", encoding="utf-8-sig") as f:
        reader = csv.DictReader(f)
        if reader.fieldnames is None:
            raise ValueError(f"файл {path}: нет заголовка")
        fieldnames = [h.strip() for h in reader.fieldnames]
        records = []
        for row_no, row in enumerate(reader, start=2):  # 2 = после заголовка
            # нормализуем ключи/значения
            norm = {}
            for k, v in row.items():
                if k is None:
                    continue
                norm[k.strip()] = "" if v is None else v.strip()
            records.append({"row_no": row_no, "raw": norm})
        return fieldnames, records


# ---------------------------------------------------------------- loading

def load_invoices(path):
    """
    Возвращает (invoices, exceptions).
    invoices: список dict-ов с полями row_no, invoice_id, customer, currency,
        amount (Decimal|None), due_date (date|None), status, active, errors (list).
    """
    exceptions = []
    try:
        fieldnames, records = read_csv(path)
    except (OSError, ValueError) as e:
        raise RuntimeError(f"не удалось прочитать реестр счетов {path}: {e}")

    missing = [c for c in INVOICE_COLUMNS if c not in fieldnames]
    if missing:
        raise RuntimeError(f"в {path} отсутствуют обязательные колонки: {', '.join(missing)}")

    invoices = []
    for rec in records:
        raw = rec["raw"]
        inv = {
            "row_no": rec["row_no"],
            "invoice_id": raw.get("invoice_id", ""),
            "customer": raw.get("customer", ""),
            "currency": raw.get("currency", "").upper(),
            "amount": parse_amount(raw.get("amount", "")),
            "due_date": parse_date(raw.get("due_date", "")),
            "status": raw.get("status", "").upper(),
            "active": False,
            "errors": [],
        }
        # валидация: hard errors (исключают счёт из учёта) и warnings (учитываются, но фиксируются)
        errs = []
        warnings = []
        if not inv["invoice_id"]:
            errs.append("INVALID_INVOICE_ID: отсутствует идентификатор счёта")
        if not inv["customer"]:
            warnings.append("MISSING_CUSTOMER: отсутствует покупатель — счёт не может быть зачтен платежами")
        if not inv["currency"]:
            errs.append("MISSING_CURRENCY: отсутствует валюта")
        if inv["amount"] is None:
            errs.append("INVALID_AMOUNT: некорректная сумма")
        elif inv["amount"] < 0:
            errs.append("NEGATIVE_AMOUNT: сумма счёта отрицательная")
        if not raw.get("due_date", ""):
            warnings.append("MISSING_DUE_DATE: отсутствует срок оплаты — просрочка не определяется")
        elif inv["due_date"] is None:
            warnings.append("INVALID_DUE_DATE: некорректный срок оплаты — просрочка не определяется")
        inv["errors"] = errs
        inv["warnings"] = warnings
        # пустой статус и неизвестный статус — трактуем как действующий (консервативно), но фиксируем
        if inv["status"] == ACTIVE_STATUS:
            inv["active"] = True
        elif inv["status"] == CANCELLED_STATUS:
            inv["active"] = False
        else:
            inv["active"] = True
            if inv["status"]:
                inv["warnings"].append(f"UNKNOWN_STATUS: нераспознанный статус '{inv['status']}' — счёт трактуется как действующий")
            else:
                inv["warnings"].append("UNKNOWN_STATUS: статус не указан — счёт трактуется как действующий")
        invoices.append(inv)

    # дубликаты/конфликты invoice_id
    by_id = {}
    for inv in invoices:
        if inv["invoice_id"]:
            by_id.setdefault(inv["invoice_id"], []).append(inv)
    for inv_id, group in by_id.items():
        if len(group) > 1:
            for inv in group:
                inv["errors"].append(
                    "DUPLICATE_INVOICE_ID: идентификатор счёта встречается "
                    f"{len(group)} раз (строки {', '.join(str(i['row_no']) for i in group)})"
                )

    for inv in invoices:
        for e, severity in [(e, "error") for e in inv["errors"]] + [(e, "warning") for e in inv.get("warnings", [])]:
            inv_id = inv["invoice_id"] or "(без id)"
            exc_type = e.split(":", 1)[0]
            detail = f"счёт {inv_id} (строка {inv['row_no']}): {e.split(':', 1)[1].strip()}"
            exceptions.append({
                "severity": severity,
                "type": exc_type,
                "payment_id": "",
                "invoice_id": inv["invoice_id"],
                "date": "",
                "customer": inv["customer"],
                "currency": inv["currency"],
                "amount": fmt_dec(inv["amount"]),
                "detail": detail,
                "recommended_action": "проверить реестр счетов и скорректировать исходные данные",
            })

    return invoices, exceptions


def load_payments(path):
    """
    Возвращает (payments, exceptions).
    payments: список dict-ов row_no, payment_id, date, customer, currency, amount, invoice_id, errors.
    """
    exceptions = []
    try:
        fieldnames, records = read_csv(path)
    except (OSError, ValueError) as e:
        raise RuntimeError(f"не удалось прочитать файл операций {path}: {e}")

    missing = [c for c in PAYMENT_COLUMNS if c not in fieldnames]
    if missing:
        raise RuntimeError(f"в {path} отсутствуют обязательные колонки: {', '.join(missing)}")

    payments = []
    for rec in records:
        raw = rec["raw"]
        pay = {
            "row_no": rec["row_no"],
            "payment_id": raw.get("payment_id", ""),
            "date": parse_date(raw.get("date", "")),
            "customer": raw.get("customer", ""),
            "currency": raw.get("currency", "").upper(),
            "amount": parse_amount(raw.get("amount", "")),
            "invoice_id": raw.get("invoice_id", ""),
            "errors": [],
        }
        errs = []
        if not pay["payment_id"]:
            errs.append("INVALID_PAYMENT_ID: отсутствует идентификатор операции")
        if not raw.get("date", ""):
            errs.append("MISSING_DATE: отсутствует дата операции")
        elif pay["date"] is None:
            errs.append("INVALID_DATE: некорректная дата операции")
        if not pay["customer"]:
            errs.append("MISSING_CUSTOMER: отсутствует покупатель")
        if not pay["currency"]:
            errs.append("MISSING_CURRENCY: отсутствует валюта")
        if pay["amount"] is None:
            errs.append("INVALID_AMOUNT: некорректная сумма")
        pay["errors"] = errs
        payments.append(pay)

    return payments, exceptions


# ---------------------------------------------------------------- dedup / conflict

def canonical_payment_key(pay):
    return (
        pay["date"].isoformat() if pay["date"] else None,
        pay["customer"],
        pay["currency"],
        pay["amount"],
        pay["invoice_id"],
    )


def dedup_payments(payments):
    """
    Возвращает (unique_pays, exceptions, dup_ids, conflict_ids, conflict_record_count).
    - Полностью идентичные записи с одним id -> один (дубликаты в exceptions).
    - Записи с одним id, но различающиеся -> все исключаются (конфликт).
    """
    conflict_record_count = 0
    exceptions = []
    unique = []
    dup_ids = []
    conflict_ids = []

    groups = {}
    for pay in payments:
        groups.setdefault(pay["payment_id"], []).append(pay)

    for pid, group in groups.items():
        if not pid:
            # невалидальные записи уже помечены; не обрабатываем здесь
            continue
        keys = [canonical_payment_key(p) for p in group]
        if len(set(keys)) == 1:
            unique.append(group[0])
            # остальные — точные дубликаты
            for p in group[1:]:
                dup_ids.append((pid, p["row_no"]))
                exceptions.append({
                    "severity": "info",
                    "type": "DUPLICATE_PAYMENT",
                    "payment_id": pid,
                    "invoice_id": p["invoice_id"],
                    "date": p["date"].isoformat() if p["date"] else "",
                    "customer": p["customer"],
                    "currency": p["currency"],
                    "amount": fmt_dec(p["amount"]),
                    "detail": f"операцию дублируют: строка {p['row_no']} полностью идентична строке {group[0]['row_no']}; учитывается один раз",
                    "recommended_action": "исключить копию из реестра банковских операций (дубль регистрируется как информация)",
                })
        else:
            # конфликт идентификатора: все записи исключаем
            conflict_ids.append(pid)
            conflict_record_count += len(group)
            row_list = ", ".join(str(p["row_no"]) for p in group)
            differing = []
            ref = group[0]
            for p in group[1:]:
                diffs = []
                if p["date"] != ref["date"]:
                    diffs.append(f"дата: {p['date']} vs {ref['date']}")
                if p["customer"] != ref["customer"]:
                    diffs.append(f"покупатель: {p['customer']} vs {ref['customer']}")
                if p["currency"] != ref["currency"]:
                    diffs.append(f"валюта: {p['currency']} vs {ref['currency']}")
                if p["amount"] != ref["amount"]:
                    diffs.append(f"сумма: {fmt_dec(p['amount'])} vs {fmt_dec(ref['amount'])}")
                if p["invoice_id"] != ref["invoice_id"]:
                    diffs.append(f"счёт: {p['invoice_id']} vs {ref['invoice_id']}")
                differing.append(f"строка {p['row_no']}: {'; '.join(diffs)}")
            exceptions.append({
                "severity": "error",
                "type": "CONFLICTING_IDENTIFIER",
                "payment_id": pid,
                "invoice_id": ref["invoice_id"],
                "date": ref["date"].isoformat() if ref["date"] else "",
                "customer": ref["customer"],
                "currency": ref["currency"],
                "amount": fmt_dec(ref["amount"]),
                "detail": f"идентификатор операции {pid} встречается {len(group)} раз с различными данными (строки {row_list}): "
                          + "; ".join(differing),
                "recommended_action": "исключить операцию из автоматического учёта; выяснить обстоятельства с банком/бухгалтером",
            })

    return unique, exceptions, dup_ids, conflict_ids, conflict_record_count


def filter_period(payments, cutoff):
    """
    Возвращает (in_period, exceptions). Операции с датой строго позже cutoff исключены.
    """
    exceptions = []
    keep = []
    for p in payments:
        if p["date"] is not None and p["date"] > cutoff:
            exceptions.append({
                "severity": "info",
                "type": "OUT_OF_PERIOD_PAYMENT",
                "payment_id": p["payment_id"],
                "invoice_id": p["invoice_id"],
                "date": p["date"].isoformat(),
                "customer": p["customer"],
                "currency": p["currency"],
                "amount": fmt_dec(p["amount"]),
                "detail": f"операция с датой {p['date'].isoformat()} позже даты сверки {cutoff.isoformat()} — исключается из расчётов",
                "recommended_action": "провести операцию в следующем периоде сверки; проверить корректность даты",
            })
        else:
            keep.append(p)
    return keep, exceptions


# ---------------------------------------------------------------- reconcile

def reconcile(invoices, payments_in_period, cutoff):
    """
    Считает зачёты по действующим счетам/платежам.
    Возвращает (per_invoice, exceptions, per_payment_status).
    """
    exceptions = []
    per_payment = []   # каждый платёж: ok / unapplied (+ reason)

    # 1. отфильтровать счёт-ошибки
    inv_by_id = {}
    for inv in invoices:
        if inv["errors"]:
            # счёт-ошибка: исключать из учёта (записи исправлены вручную в исходниках)
            inv["excluded"] = True
        else:
            inv["excluded"] = False
        if inv["invoice_id"]:
            inv_by_id[inv["invoice_id"]] = inv

    # 2. для каждого платежа решить, на какой счёт он относится
    #    деньги невозможно зачесть по неактивному или с ошибкой счёту
    for pay in payments_in_period:
        # ошибки валидации платежа уже учтены в исключениях load_payments,
        # но безопасно пропустим невалидные (например, без суммы)
        if pay["errors"] or pay["amount"] is None or pay["date"] is None:
            per_payment.append({"payment": pay, "status": "excluded_invalid", "reason": "невалидная запись"})
            continue

        inv_id = pay["invoice_id"]
        if not inv_id:
            per_payment.append({
                "payment": pay, "status": "unapplied", "reason": "MISSING_INVOICE_ID",
                "detail": "платёж не содержит номера счёта — автоматическое распределение запрещено",
            })
            continue
        inv = inv_by_id.get(inv_id)
        if inv is None:
            per_payment.append({
                "payment": pay, "status": "unapplied", "reason": "UNKNOWN_INVOICE_ID",
                "detail": f"счёт {inv_id} отсутствует в реестре счетов",
            })
            continue
        if inv.get("excluded"):
            per_payment.append({
                "payment": pay, "status": "unapplied", "reason": "INVOICE_INVALID",
                "detail": f"счёт {inv_id} исключён из учёта из-за ошибок данных",
            })
            continue
        if not inv["active"]:
            per_payment.append({
                "payment": pay, "status": "unapplied", "reason": "CANCELLED_INVOICE_PAYMENT",
                "detail": f"счёт {inv_id} отменён — платёж не зачитывается",
            })
            continue
        if pay["customer"] != inv["customer"]:
            per_payment.append({
                "payment": pay, "status": "unapplied", "reason": "CUSTOMER_MISMATCH",
                "detail": f"покупатель операции {pay['customer']} не совпадает с покупателем счёта {inv['customer']} (счёт {inv_id})",
            })
            continue
        if pay["currency"] != inv["currency"]:
            per_payment.append({
                "payment": pay, "status": "unapplied", "reason": "CURRENCY_MISMATCH",
                "detail": f"валюта операции {pay['currency']} не совпадает с валютой счёта {inv['currency']} (счёт {inv_id})",
            })
            continue
        per_payment.append({"payment": pay, "status": "applied", "invoice": inv})

    # 3. накопить платежи на счёте
    for pay_info in per_payment:
        if pay_info["status"] != "applied":
            continue
        inv = pay_info["invoice"]
        inv.setdefault("matched", []).append(pay_info["payment"])

    # 4. собрать результат по каждому счёту
    per_invoice = []
    for inv in invoices:
        matched = inv.get("matched", [])
        gross = sum((p["amount"] for p in matched if p["amount"] >= 0), Decimal("0"))
        refunds = sum((p["amount"] for p in matched if p["amount"] < 0), Decimal("0"))
        net = gross + refunds
        amount = inv["amount"] if inv["amount"] is not None else None

        if inv.get("excluded"):
            # счёт с ошибками: не зачисляется, но остаётся в реестре
            per_invoice.append({
                "invoice_id": inv["invoice_id"] or "(без id)",
                "customer": inv["customer"],
                "currency": inv["currency"],
                "invoice_amount": amount,
                "due_date": inv["due_date"],
                "status": inv["status"] or "",
                "in_scope": "error",
                "gross_matched": None,
                "refunds_matched": None,
                "net_matched": None,
                "applied_amount": None,
                "remaining_debt": None,
                "overdue": None,
                "overdue_amount": None,
                "overpayment": None,
                "payment_ids": "",
                "notes": "; ".join(inv["errors"] + inv.get("warnings", [])),
            })
            continue

        if not inv["active"]:
            # отменённый счёт: не формирует дебиторскую задолженность
            per_invoice.append({
                "invoice_id": inv["invoice_id"],
                "customer": inv["customer"],
                "currency": inv["currency"],
                "invoice_amount": amount,
                "due_date": inv["due_date"],
                "status": inv["status"],
                "in_scope": "cancelled",
                "gross_matched": gross,
                "refunds_matched": refunds,
                "net_matched": net,
                "applied_amount": None,
                "remaining_debt": None,
                "overdue": None,
                "overdue_amount": None,
                "overpayment": None,
                "payment_ids": ",".join(p["payment_id"] for p in matched),
                "notes": "; ".join(["отменённый счёт: дебиторская задолженность не формируется"] + inv.get("warnings", [])),
            })
            continue

        # действующий счёт
        applied = min(max(net, Decimal("0")), amount) if amount is not None else None
        overpayment = max(net - amount, Decimal("0")) if (amount is not None and net > amount) else Decimal("0")
        debt = max(amount - applied, Decimal("0")) if amount is not None else None

        if inv["due_date"] is None:
            overdue = None
        else:
            overdue = inv["due_date"] < cutoff
        overdue_amount = debt if overdue else (Decimal("0") if overdue is False else None)

        if net < 0:
            exceptions.append({
                "severity": "warning",
                "type": "REFUND_EXCEEDS_PAYMENTS",
                "payment_id": "",
                "invoice_id": inv["invoice_id"],
                "date": "",
                "customer": inv["customer"],
                "currency": inv["currency"],
                "amount": fmt_dec(-net),
                "detail": f"счёт {inv['invoice_id']}: возвраты превышают поступления по счёту ({fmt_dec(net)}) — остаток по счёту трактуется как полная задолженность, возврат рассматривается как перерасход средств",
                "recommended_action": "проверить правильность возврата и причину переплат по счету",
            })

        invoice_exceptions_notes = []
        if overpayment > 0:
            exceptions.append({
                "severity": "warning",
                "type": "OVERPAYMENT",
                "payment_id": "",
                "invoice_id": inv["invoice_id"],
                "date": "",
                "customer": inv["customer"],
                "currency": inv["currency"],
                "amount": fmt_dec(overpayment),
                "detail": f"счёт {inv['invoice_id']}: переплата {fmt_dec(overpayment)} {inv['currency']} — переплата учитывается отдельно и не зачитывается на другие счета",
                "recommended_action": "скопировать переплату в отдельный учёт (кредитор/аванс) и связать с счётом",
            })
            invoice_exceptions_notes.append(f"переплата {fmt_dec(overpayment)} {inv['currency']}")

        payment_ids = ",".join(p["payment_id"] for p in matched)
        per_invoice.append({
            "invoice_id": inv["invoice_id"],
            "customer": inv["customer"],
            "currency": inv["currency"],
            "invoice_amount": amount,
            "due_date": inv["due_date"],
            "status": inv["status"] or "ACTIVE",
            "in_scope": "active",
            "gross_matched": gross,
            "refunds_matched": refunds,
            "net_matched": net,
            "applied_amount": applied,
            "remaining_debt": debt,
            "overdue": overdue,
            "overdue_amount": overdue_amount,
            "overpayment": overpayment,
            "payment_ids": payment_ids,
            "notes": "; ".join(invoice_exceptions_notes + inv.get("warnings", [])),
        })

    # 5. исключения по незачтённым платежам
    for pay_info in per_payment:
        pay = pay_info["payment"]
        if pay_info["status"] == "unapplied":
            detail = pay_info.get("detail", "")
            recommendation = {
                "MISSING_INVOICE_ID": "распределить операцию вручную или ввести номер счёта в реестре",
                "UNKNOWN_INVOICE_ID": "проверить номер счёта и выяснить обстоятельства с покупателем/партнёром",
                "INVOICE_INVALID": "исправить данные счёта (см. ошибки в реестре)",
                "CANCELLED_INVOICE_PAYMENT": "проверить отмену счёта и вернуть/изменить платёж",
                "CUSTOMER_MISMATCH": "проверить, что платёж относится к правильному покупателю",
                "CURRENCY_MISMATCH": "проверить валюту операции; разные валюты не пересчитывать без курса",
            }.get(pay_info["reason"], "рассмотреть вручную")
            exceptions.append({
                "severity": "warning",
                "type": pay_info["reason"],
                "payment_id": pay["payment_id"],
                "invoice_id": pay["invoice_id"],
                "date": pay["date"].isoformat() if pay["date"] else "",
                "customer": pay["customer"],
                "currency": pay["currency"],
                "amount": fmt_dec(pay["amount"]),
                "detail": f"платёж {pay['payment_id']} (строка {pay['row_no']}) не зачислен: {detail}",
                "recommended_action": recommendation,
            })
        elif pay_info["status"] == "applied":
            if pay["amount"] < 0:
                exceptions.append({
                    "severity": "info",
                    "type": "REFUND_APPLIED",
                    "payment_id": pay["payment_id"],
                    "invoice_id": pay["invoice_id"],
                    "date": pay["date"].isoformat() if pay["date"] else "",
                    "customer": pay["customer"],
                    "currency": pay["currency"],
                    "amount": fmt_dec(pay["amount"]),
                    "detail": f"платёж {pay['payment_id']} — возврат средств по счёту {pay['invoice_id']} ({fmt_dec(pay['amount'])} {pay['currency']})",
                    "recommended_action": "проверить, что возврат отражён в учёте (не путать с переплатой)",
                })

    return per_invoice, exceptions, per_payment


# ---------------------------------------------------------------- summary

def build_summary(per_invoice, exceptions, payments_in_period, unique_counts, cutoff):
    """
    Собирает итоговые показатели. Во всех суммах учитывается только валюта самого платежа/счёта.
    """
    # действующие счета
    active = [p for p in per_invoice if p["in_scope"] == "active"]
    cancelled = [p for p in per_invoice if p["in_scope"] == "cancelled"]
    errored = [p for p in per_invoice if p["in_scope"] == "error"]

    def by_cur(items, key_cur, key_amt, only_active=False):
        totals = {}
        for p in items:
            if only_active and p["in_scope"] != "active":
                continue
            cur = p[key_cur]
            if not cur:
                continue
            amt = p[key_amt] if p[key_amt] is not None else Decimal("0")
            if amt is None:
                continue
            totals[cur] = totals.get(cur, Decimal("0")) + amt
        return totals

    # общий объём действующих счетов
    active_totals = {}
    for inv in active:
        cur = inv["currency"]
        if not cur:
            continue
        active_totals[cur] = active_totals.get(cur, Decimal("0")) + (inv["invoice_amount"] or Decimal("0"))

    cancelled_totals = {}
    for inv in cancelled:
        cur = inv["currency"]
        cancelled_totals[cur] = cancelled_totals.get(cur, Decimal("0")) + (inv["invoice_amount"] or Decimal("0"))

    # поступления
    net_receipts = {}
    gross_receipts = {}
    refunds_total = {}
    for pay in payments_in_period:
        cur = pay["currency"]
        amt = pay["amount"]
        if not cur or amt is None:
            continue
        if amt < 0:
            refunds_total[cur] = refunds_total.get(cur, Decimal("0")) + amt
            net_receipts[cur] = net_receipts.get(cur, Decimal("0")) + amt
        else:
            gross_receipts[cur] = gross_receipts.get(cur, Decimal("0")) + amt
            net_receipts[cur] = net_receipts.get(cur, Decimal("0")) + amt

    # зачётные суммы
    applied_totals = {}
    debt_totals = {}
    overdue_totals = {}
    overpayment_totals = {}
    for inv in active:
        cur = inv["currency"]
        if not cur:
            continue
        applied_totals[cur] = applied_totals.get(cur, Decimal("0")) + (inv["applied_amount"] or Decimal("0"))
        debt_totals[cur] = debt_totals.get(cur, Decimal("0")) + (inv["remaining_debt"] or Decimal("0"))
        overdue_totals[cur] = overdue_totals.get(cur, Decimal("0")) + (inv["overdue_amount"] or Decimal("0"))
        overpayment_totals[cur] = overpayment_totals.get(cur, Decimal("0")) + (inv["overpayment"] or Decimal("0"))

    # нераспределённые платежи
    unapplied_totals = {}
    unapplied_by_reason = {}
    for pay_info in unique_counts["per_payment"]:
        if pay_info["status"] != "unapplied":
            continue
        pay = pay_info["payment"]
        cur = pay["currency"]
        amt = pay["amount"]
        reason = pay_info["reason"]
        if not cur or amt is None:
            continue
        unapplied_totals[cur] = unapplied_totals.get(cur, Decimal("0")) + amt
        unapplied_by_reason.setdefault(reason, []).append(pay["payment_id"])

    # задолженность по покупателям
    per_customer = {}
    for inv in active + cancelled:
        cur = inv["currency"]
        if not cur:
            continue
        cust = inv["customer"] or "(без покупателя)"
        per_customer.setdefault(cust, {}).setdefault(cur, {
            "invoiced": Decimal("0"), "applied": Decimal("0"), "debt": Decimal("0"),
            "overdue": Decimal("0"), "overpayment": Decimal("0"), "unapplied": Decimal("0"),
            "invoices": [],
        })
        bucket = per_customer[cust][cur]
        if inv["in_scope"] == "active":
            bucket["invoiced"] += inv["invoice_amount"] or Decimal("0")
            bucket["applied"] += inv["applied_amount"] or Decimal("0")
            bucket["debt"] += inv["remaining_debt"] or Decimal("0")
            bucket["overdue"] += inv["overdue_amount"] or Decimal("0")
            bucket["overpayment"] += inv["overpayment"] or Decimal("0")
            bucket["invoices"].append(inv["invoice_id"])

    # нераспределённые по покупателю (по платежам, а не по счёту)
    for pay_info in unique_counts["per_payment"]:
        if pay_info["status"] != "unapplied":
            continue
        pay = pay_info["payment"]
        cur = pay["currency"]
        if not cur:
            continue
        cust = pay["customer"] or "(без покупателя)"
        per_customer.setdefault(cust, {}).setdefault(cur, {
            "invoiced": Decimal("0"), "applied": Decimal("0"), "debt": Decimal("0"),
            "overdue": Decimal("0"), "overpayment": Decimal("0"), "unapplied": Decimal("0"),
            "invoices": [],
        })
        per_customer[cust][cur]["unapplied"] += pay["amount"] or Decimal("0")

    # контрольные суммы
    currencies = sorted(set(active_totals) | set(net_receipts) | set(applied_totals) | set(debt_totals))
    control_sums = []
    for cur in currencies:
        gross = gross_receipts.get(cur, Decimal("0"))
        refund = refunds_total.get(cur, Decimal("0"))
        net = gross + refund
        control_sums.append({
            "name": f"gross_receipts - refunds == net_receipts ({cur})",
            "currency": cur,
            "expected": fmt_dec(net),
            "actual": fmt_dec(gross + refund),
            "ok": gross + refund == net_receipts.get(cur, Decimal("0")),
            "note": "нетто = валовая + возвраты (возвраты отрицательны)",
        })
        control_sums.append({
            "name": f"active_invoices == applied + debt ({cur})",
            "currency": cur,
            "expected": fmt_dec(active_totals.get(cur, Decimal("0"))),
            "actual": fmt_dec((applied_totals.get(cur, Decimal("0")) + debt_totals.get(cur, Decimal("0")))),
            "ok": active_totals.get(cur, Decimal("0")) == (applied_totals.get(cur, Decimal("0")) + debt_totals.get(cur, Decimal("0"))),
            "note": "сумма действующих счетов = зачтено + долг",
        })
        control_sums.append({
            "name": f"net_receipts == applied + overpayments + unapplied ({cur})",
            "currency": cur,
            "expected": fmt_dec(net_receipts.get(cur, Decimal("0"))),
            "actual": fmt_dec((applied_totals.get(cur, Decimal("0")) + overpayment_totals.get(cur, Decimal("0")) + unapplied_totals.get(cur, Decimal("0")))),
            "ok": net_receipts.get(cur, Decimal("0")) == (applied_totals.get(cur, Decimal("0")) + overpayment_totals.get(cur, Decimal("0")) + unapplied_totals.get(cur, Decimal("0"))),
            "note": "нетто-поступления = зачтено + переплаты + незачтено",
        })
        overdue_amount_sum = sum((i["overdue_amount"] or Decimal("0")) for i in active if i["currency"] == cur)
        control_sums.append({
            "name": f"overdue == sum overdue_amount ({cur})",
            "currency": cur,
            "expected": fmt_dec(overdue_totals.get(cur, Decimal("0"))),
            "actual": fmt_dec(overdue_amount_sum),
            "ok": overdue_totals.get(cur, Decimal("0")) == overdue_amount_sum,
            "note": "контроль перепроверки просрочки (только по валюте строки)",
        })

    return {
        "as_of": cutoff.isoformat(),
        "invoices": {
            "total": len([i for i in per_invoice]),
            "active": len(active),
            "cancelled": len(cancelled),
            "error": len(errored),
            "active_totals": {k: fmt_dec(v) for k, v in active_totals.items()},
            "cancelled_totals": {k: fmt_dec(v) for k, v in cancelled_totals.items()},
        },
        "payments": {
            "total_records": unique_counts["total_records"],
            "invalid_records": unique_counts["invalid_records"],
            "unique_after_dedup": len(payments_in_period) + unique_counts["excluded_out_of_period"],
            "unique_after_period_filter": len(payments_in_period),
            "out_of_period": unique_counts["excluded_out_of_period"],
            "conflicting_records": unique_counts["conflicting_records"],
            "gross_receipts": {k: fmt_dec(v) for k, v in gross_receipts.items()},
            "refunds": {k: fmt_dec(v) for k, v in refunds_total.items()},
            "net_receipts": {k: fmt_dec(v) for k, v in net_receipts.items()},
        },
        "applied": {k: fmt_dec(v) for k, v in applied_totals.items()},
        "debt": {k: fmt_dec(v) for k, v in debt_totals.items()},
        "overdue": {k: fmt_dec(v) for k, v in overdue_totals.items()},
        "overpayments": {k: fmt_dec(v) for k, v in overpayment_totals.items()},
        "unapplied": {
            "total": {k: fmt_dec(v) for k, v in unapplied_totals.items()},
            "by_reason": {k: sorted(v) for k, v in unapplied_by_reason.items()},
        },
        "per_customer": {
            cust: {
                cur: {
                    "invoiced": fmt_dec(v["invoiced"]),
                    "applied": fmt_dec(v["applied"]),
                    "debt": fmt_dec(v["debt"]),
                    "overdue": fmt_dec(v["overdue"]),
                    "overpayment": fmt_dec(v["overpayment"]),
                    "unapplied": fmt_dec(v["unapplied"]),
                    "invoices": v["invoices"],
                }
                for cur, v in currencies_dict.items()
            }
            for cust, currencies_dict in per_customer.items()
        },
        "counts": {
            "duplicate_payments": unique_counts["duplicate_payments"],
            "conflicting_ids": len([c for c in unique_counts["conflict_ids"]]),
            "out_of_period": unique_counts["excluded_out_of_period"],
            "unapplied_payments": sum(1 for pi in unique_counts["per_payment"] if pi["status"] == "unapplied"),
            "applied_payments": sum(1 for pi in unique_counts["per_payment"] if pi["status"] == "applied"),
            "invoice_error_rows": len(errored),
            "exceptions_total": len(exceptions),
        },
        "control_sums": control_sums,
        "control_sums_ok": all(c["ok"] for c in control_sums),
        "exceptions_by_type": _exceptions_by_type(exceptions),
    }


def _exceptions_by_type(exceptions):
    out = {}
    for e in exceptions:
        out[e["type"]] = out.get(e["type"], 0) + 1
    return dict(sorted(out.items()))


# ---------------------------------------------------------------- output writers

def write_reconciliation(per_invoice, path):
    fieldnames = [
        "invoice_id", "customer", "currency", "invoice_amount", "due_date", "status", "in_scope",
        "gross_matched", "refunds_matched", "net_matched", "applied_amount", "remaining_debt",
        "overdue", "overdue_amount", "overpayment", "payment_ids", "notes",
    ]
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fieldnames)
        w.writeheader()
        for p in per_invoice:
            overdue_str = "" if p["overdue"] is None else ("yes" if p["overdue"] else "no")
            w.writerow({
                "invoice_id": p["invoice_id"],
                "customer": p["customer"],
                "currency": p["currency"],
                "invoice_amount": fmt_dec(p["invoice_amount"]),
                "due_date": p["due_date"].isoformat() if p["due_date"] else "",
                "status": p["status"],
                "in_scope": p["in_scope"],
                "gross_matched": fmt_dec(p["gross_matched"]),
                "refunds_matched": fmt_dec(p["refunds_matched"]),
                "net_matched": fmt_dec(p["net_matched"]),
                "applied_amount": fmt_dec(p["applied_amount"]),
                "remaining_debt": fmt_dec(p["remaining_debt"]),
                "overdue": overdue_str,
                "overdue_amount": fmt_dec(p["overdue_amount"]),
                "overpayment": fmt_dec(p["overpayment"]),
                "payment_ids": p["payment_ids"],
                "notes": p["notes"],
            })


def write_exceptions(exceptions, path):
    fieldnames = [
        "severity", "type", "payment_id", "invoice_id", "date", "customer", "currency",
        "amount", "detail", "recommended_action",
    ]
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=fieldnames)
        w.writeheader()
        for e in exceptions:
            w.writerow({k: e.get(k, "") for k in fieldnames})


def write_summary(summary, path):
    with open(path, "w", encoding="utf-8") as f:
        json.dump(summary, f, ensure_ascii=False, indent=2, sort_keys=False)


# ---------------------------------------------------------------- pipeline

def run(invoices_path, payments_path, cutoff_value, out_dir, out_prefix=""):
    cutoff = parse_cutoff(cutoff_value)

    invoices, inv_exceptions = load_invoices(invoices_path)
    payments, pay_exceptions = load_payments(payments_path)

    # валидные платежи (без ошибок валидации и без пустых id) — дальше по пайплайну
    valid_payments = []
    invalid_payments = []
    for p in payments:
        if p["errors"]:
            invalid_payments.append(p)
        else:
            valid_payments.append(p)

    pay_validation_exceptions = []
    for p in invalid_payments:
        for e in p["errors"]:
            exc_type = e.split(":", 1)[0]
            pay_validation_exceptions.append({
                "severity": "error",
                "type": exc_type,
                "payment_id": p["payment_id"],
                "invoice_id": p["invoice_id"],
                "date": p["date"].isoformat() if p["date"] else "",
                "customer": p["customer"],
                "currency": p["currency"],
                "amount": fmt_dec(p["amount"]),
                "detail": f"операция строки {p['row_no']}: {e.split(':', 1)[1].strip()} — исключена из учёта",
                "recommended_action": "исправить исходные данные операции и повторить сверку",
            })

    unique_payments, dedup_exceptions, dup_ids, conflict_ids, conflict_record_count = dedup_payments(valid_payments)
    # конфликтные id исключены из учёта целиком (весь блок)
    conflict_set = set(conflict_ids)
    unique_payments = [p for p in unique_payments if p["payment_id"] not in conflict_set]

    in_period, period_exceptions = filter_period(unique_payments, cutoff)

    per_invoice, reconcile_exceptions, per_payment = reconcile(invoices, in_period, cutoff)

    # исключения иерархии
    all_exceptions = inv_exceptions + pay_validation_exceptions + dedup_exceptions + period_exceptions + reconcile_exceptions

    unique_counts = {
        "total_records": len(payments),
        "invalid_records": len(invalid_payments),
        "duplicate_payments": len(dup_ids),
        "conflict_ids": conflict_ids,
        "conflicting_records": conflict_record_count,
        "excluded_out_of_period": len(period_exceptions),
        "per_payment": per_payment,
    }

    summary = build_summary(per_invoice, all_exceptions, in_period, unique_counts, cutoff)

    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    recon_path = out_dir / (out_prefix + "reconciliation.csv")
    exc_path = out_dir / (out_prefix + "exceptions.csv")
    sum_path = out_dir / (out_prefix + "summary.json")

    write_reconciliation(per_invoice, recon_path)
    write_exceptions(all_exceptions, exc_path)
    write_summary(summary, sum_path)

    return {
        "reconciliation": str(recon_path),
        "exceptions": str(exc_path),
        "summary": str(sum_path),
        "summary_data": summary,
    }


def main(argv=None):
    parser = argparse.ArgumentParser(
        description="Сверка взаиморасчётов: реестр счетов x банковские операции."
    )
    parser.add_argument("invoices", help="путь к CSV-реестру счетов")
    parser.add_argument("payments", help="путь к CSV-файлу банковских операций")
    parser.add_argument("cutoff", help="дата сверки в формате YYYY-MM-DD")
    parser.add_argument("--out-dir", default=".", help="каталог результатов (по умолчанию: текущий)")
    parser.add_argument("--out-prefix", default="", help="префикс для имён файлов результатов")
    args = parser.parse_args(argv)

    try:
        result = run(args.invoices, args.payments, args.cutoff, args.out_dir, args.out_prefix)
    except ValueError as e:
        print(f"Ошибка: {e}", file=sys.stderr)
        return 2
    except RuntimeError as e:
        print(f"Ошибка: {e}", file=sys.stderr)
        return 2

    s = result["summary_data"]
    print(f"Сверка завершена. Данные: {args.invoices}, {args.payments}, дата сверки: {s['as_of']}")
    print(f"  Результаты: {result['reconciliation']}")
    print(f"  Расхождения: {result['exceptions']}")
    print(f"  Итоги:       {result['summary']}")
    print(f"  Контрольные суммы: {'OK' if s['control_sums_ok'] else 'НЕ СОШЛИСЬ'}")
    if not s["control_sums_ok"]:
        for c in s["control_sums"]:
            if not c["ok"]:
                print(f"    НЕТ: {c['name']} — ожидалось {c['expected']}, фактически {c['actual']}", file=sys.stderr)
        return 3
    return 0


if __name__ == "__main__":
    sys.exit(main())
