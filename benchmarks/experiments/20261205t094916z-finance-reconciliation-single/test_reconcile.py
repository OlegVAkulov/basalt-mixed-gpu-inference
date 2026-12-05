#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Автоматические тесты для reconcile.py.

Запуск:
    python -m unittest test_reconcile.py -v
    python test_reconcile.py

Временные файлы создаются в рабочей директории с уникальным префиксом
.test_<uuid>_ (песочница запрещает запись во вложенные папки и %TEMP%) и
удаляются автоматически.
"""
from __future__ import annotations

import csv
import json
import subprocess
import sys
import unittest
import uuid
from datetime import date
from decimal import Decimal
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import reconcile as rc  # noqa: E402


def write_csv(path, fieldnames, rows):
    with open(path, "w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, fieldnames=fieldnames)
        writer.writeheader()
        for row in rows:
            writer.writerow(row)


class WorkspaceTemp:
    """Уникальный префикс временных файлов внутри рабочей директории."""

    def __init__(self):
        self.prefix = f".test_{uuid.uuid4().hex[:12]}_"

    def path(self, name):
        return HERE / (self.prefix + name)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        for p in HERE.glob(f"{self.prefix}*"):
            try:
                p.unlink()
            except OSError:
                pass
        return False


class TestHelpers(unittest.TestCase):
    def test_parse_date_valid(self):
        self.assertEqual(rc.parse_date("2026-11-30"), date(2026, 11, 30))

    def test_parse_date_rejects_garbage(self):
        self.assertIsNone(rc.parse_date("30.11.2026"))
        self.assertIsNone(rc.parse_date("2026-13-01"))
        self.assertIsNone(rc.parse_date(""))
        self.assertIsNone(rc.parse_date(None))
        self.assertIsNone(rc.parse_date("2026-11-30T00:00:00"))

    def test_parse_amount_valid(self):
        self.assertEqual(rc.parse_amount("120000"), Decimal("120000"))
        self.assertEqual(rc.parse_amount("1 200.50"), Decimal("1200.50"))
        self.assertEqual(rc.parse_amount("1,5"), Decimal("1.5"))
        self.assertEqual(rc.parse_amount("-1500.25"), Decimal("-1500.25"))

    def test_parse_amount_rejects(self):
        self.assertIsNone(rc.parse_amount(""))
        self.assertIsNone(rc.parse_amount("abc"))
        self.assertIsNone(rc.parse_amount("12 3 4 a"))
        # пробелы игнорируются: "12 3 4" разбирается как 1234
        self.assertEqual(rc.parse_amount("12 3 4"), Decimal("1234"))

    def test_fmt_dec(self):
        self.assertEqual(rc.fmt_dec(Decimal("120000.00")), "120000")
        self.assertEqual(rc.fmt_dec(Decimal("1.50")), "1.5")
        self.assertEqual(rc.fmt_dec(Decimal("-15000")), "-15000")
        self.assertEqual(rc.fmt_dec(None), "")

    def test_parse_cutoff_invalid(self):
        with self.assertRaises(ValueError):
            rc.parse_cutoff("30.11.2026")


class TestPipeline(unittest.TestCase):
    """Тестируют пайплайн на синтетических данных (API реального модуля)."""

    def build(self, invoices, payments, cutoff="2026-11-30"):
        with WorkspaceTemp() as tmp:
            inv_path = tmp.path("invoices.csv")
            pay_path = tmp.path("payments.csv")
            write_csv(inv_path, rc.INVOICE_COLUMNS, invoices)
            write_csv(pay_path, rc.PAYMENT_COLUMNS, payments)
            inv, inv_exc = rc.load_invoices(str(inv_path))
            pay, pay_exc = rc.load_payments(str(pay_path))
            unique, dedup_exc, dup_ids, conflict_ids, conflict_count = rc.dedup_payments(
                [p for p in pay if not p["errors"]]
            )
            conflict_set = set(conflict_ids)
            unique = [p for p in unique if p["payment_id"] not in conflict_set]
            in_period, period_exc = rc.filter_period(unique, rc.parse_date(cutoff))
            per_invoice, _, per_payment = rc.reconcile(inv, in_period, rc.parse_date(cutoff))
            return {
                "invoices": inv, "payments": pay, "in_period": in_period,
                "per_invoice": per_invoice, "per_payment": per_payment,
                "dedup_exc": dedup_exc, "period_exc": period_exc,
                "conflict_count": conflict_count, "dup_ids": dup_ids,
            }

    def invoice(self, result, inv_id):
        return next(p for p in result["per_invoice"] if p["invoice_id"] == inv_id)

    def test_partial_payment_debt(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "10000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "2026-11-10", "customer": "A", "currency": "RUB", "amount": "4000", "invoice_id": "INV-1"}],
        )
        inv = self.invoice(result, "INV-1")
        self.assertEqual(inv["applied_amount"], Decimal("4000"))
        self.assertEqual(inv["remaining_debt"], Decimal("6000"))
        self.assertTrue(inv["overdue"])

    def test_overpayment_not_applied_elsewhere(self):
        result = self.build(
            [
                {"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "80000", "due_date": "2026-12-05", "status": "ACTIVE"},
                {"invoice_id": "INV-2", "customer": "A", "currency": "RUB", "amount": "5000", "due_date": "2026-11-20", "status": "ACTIVE"},
            ],
            [{"payment_id": "P1", "date": "2026-11-25", "customer": "A", "currency": "RUB", "amount": "90000", "invoice_id": "INV-1"}],
        )
        inv1 = self.invoice(result, "INV-1")
        self.assertEqual(inv1["overpayment"], Decimal("10000"))
        self.assertEqual(inv1["remaining_debt"], Decimal("0"))
        # переплата НЕ зачитывается на INV-2
        inv2 = self.invoice(result, "INV-2")
        self.assertEqual(inv2["applied_amount"], Decimal("0"))
        self.assertEqual(inv2["remaining_debt"], Decimal("5000"))

    def test_duplicate_counted_once(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "120000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [
                {"payment_id": "P1", "date": "2026-11-10", "customer": "A", "currency": "RUB", "amount": "100000", "invoice_id": "INV-1"},
                {"payment_id": "P1", "date": "2026-11-10", "customer": "A", "currency": "RUB", "amount": "100000", "invoice_id": "INV-1"},
            ],
        )
        inv = self.invoice(result, "INV-1")
        self.assertEqual(inv["gross_matched"], Decimal("100000"))
        self.assertEqual(len(result["dup_ids"]), 1)

    def test_conflicting_id_excluded(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "100000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [
                {"payment_id": "P1", "date": "2026-11-10", "customer": "A", "currency": "RUB", "amount": "100000", "invoice_id": "INV-1"},
                {"payment_id": "P1", "date": "2026-11-10", "customer": "A", "currency": "RUB", "amount": "90000", "invoice_id": "INV-1"},
            ],
        )
        self.assertEqual(result["conflict_count"], 2)
        self.assertEqual(result["in_period"], [])
        inv = self.invoice(result, "INV-1")
        self.assertEqual(inv["applied_amount"], Decimal("0"))

    def test_out_of_period_excluded(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "2026-12-01", "customer": "A", "currency": "RUB", "amount": "1000", "invoice_id": "INV-1"}],
            cutoff="2026-11-30",
        )
        self.assertEqual(result["in_period"], [])
        self.assertEqual(len(result["period_exc"]), 1)

    def test_boundary_due_date_not_overdue(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-30", "status": "ACTIVE"}],
            [],
        )
        inv = self.invoice(result, "INV-1")
        self.assertFalse(inv["overdue"])
        self.assertEqual(inv["remaining_debt"], Decimal("1000"))

    def test_due_day_before_cutoff_is_overdue(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-29", "status": "ACTIVE"}],
            [],
        )
        self.assertTrue(self.invoice(result, "INV-1")["overdue"])

    def test_refund_applied_to_invoice(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "60000", "due_date": "2026-11-28", "status": "ACTIVE"}],
            [
                {"payment_id": "P1", "date": "2026-11-20", "customer": "A", "currency": "RUB", "amount": "60000", "invoice_id": "INV-1"},
                {"payment_id": "P2", "date": "2026-11-29", "customer": "A", "currency": "RUB", "amount": "-15000", "invoice_id": "INV-1"},
            ],
        )
        inv = self.invoice(result, "INV-1")
        self.assertEqual(inv["net_matched"], Decimal("45000"))
        self.assertEqual(inv["applied_amount"], Decimal("45000"))
        self.assertEqual(inv["remaining_debt"], Decimal("15000"))

    def test_cancelled_invoice_ignored(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "50000", "due_date": "2026-11-15", "status": "CANCELLED"}],
            [{"payment_id": "P1", "date": "2026-11-25", "customer": "A", "currency": "RUB", "amount": "50000", "invoice_id": "INV-1"}],
        )
        inv = self.invoice(result, "INV-1")
        self.assertEqual(inv["in_scope"], "cancelled")
        self.assertIsNone(inv["remaining_debt"])
        unapplied = [pi for pi in result["per_payment"] if pi["status"] == "unapplied"]
        self.assertEqual(len(unapplied), 1)
        self.assertEqual(unapplied[0]["reason"], "CANCELLED_INVOICE_PAYMENT")

    def test_currency_separation(self):
        result = self.build(
            [
                {"invoice_id": "INV-EUR", "customer": "A", "currency": "EUR", "amount": "2500", "due_date": "2026-11-22", "status": "ACTIVE"},
                {"invoice_id": "INV-RUB", "customer": "A", "currency": "RUB", "amount": "2500", "due_date": "2026-11-22", "status": "ACTIVE"},
            ],
            [{"payment_id": "P1", "date": "2026-11-23", "customer": "A", "currency": "EUR", "amount": "2000", "invoice_id": "INV-EUR"}],
        )
        inv_eur = self.invoice(result, "INV-EUR")
        inv_rub = self.invoice(result, "INV-RUB")
        self.assertEqual(inv_eur["applied_amount"], Decimal("2000"))
        self.assertEqual(inv_eur["remaining_debt"], Decimal("500"))
        self.assertEqual(inv_rub["applied_amount"], Decimal("0"))
        self.assertEqual(inv_rub["remaining_debt"], Decimal("2500"))

    def test_customer_mismatch(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "EPSILON", "currency": "RUB", "amount": "30000", "due_date": "2026-11-30", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "2026-11-27", "customer": "ZETA", "currency": "RUB", "amount": "30000", "invoice_id": "INV-1"}],
        )
        unapplied = [pi for pi in result["per_payment"] if pi["status"] == "unapplied"]
        self.assertEqual(len(unapplied), 1)
        self.assertEqual(unapplied[0]["reason"], "CUSTOMER_MISMATCH")

    def test_currency_mismatch(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "EUR", "amount": "2500", "due_date": "2026-11-22", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "2026-11-24", "customer": "A", "currency": "RUB", "amount": "20000", "invoice_id": "INV-1"}],
        )
        unapplied = [pi for pi in result["per_payment"] if pi["status"] == "unapplied"]
        self.assertEqual(len(unapplied), 1)
        self.assertEqual(unapplied[0]["reason"], "CURRENCY_MISMATCH")

    def test_missing_invoice_id_unapplied(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "2026-11-24", "customer": "A", "currency": "RUB", "amount": "40000", "invoice_id": ""}],
        )
        unapplied = [pi for pi in result["per_payment"] if pi["status"] == "unapplied"]
        self.assertEqual(len(unapplied), 1)
        self.assertEqual(unapplied[0]["reason"], "MISSING_INVOICE_ID")

    def test_unknown_invoice_id_unapplied(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "2026-11-28", "customer": "A", "currency": "RUB", "amount": "5000", "invoice_id": "INV-999"}],
        )
        unapplied = [pi for pi in result["per_payment"] if pi["status"] == "unapplied"]
        self.assertEqual(len(unapplied), 1)
        self.assertEqual(unapplied[0]["reason"], "UNKNOWN_INVOICE_ID")

    def test_invalid_payment_excluded(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"}],
            [{"payment_id": "P1", "date": "not-a-date", "customer": "A", "currency": "RUB", "amount": "1000", "invoice_id": "INV-1"}],
        )
        self.assertIsNone(result["payments"][0]["date"])
        self.assertEqual(result["in_period"], [])

    def test_invoice_invalid_rows_excluded(self):
        result = self.build(
            [
                {"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"},
                {"invoice_id": "INV-2", "customer": "B", "currency": "RUB", "amount": "not-a-number", "due_date": "2026-11-20", "status": "ACTIVE"},
            ],
            [],
        )
        excluded = [p for p in result["per_invoice"] if p["in_scope"] == "error"]
        self.assertEqual(len(excluded), 1)
        self.assertEqual(excluded[0]["invoice_id"], "INV-2")

    def test_unknown_status_invoice_treated_as_active(self):
        result = self.build(
            [{"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "OPEN"}],
            [],
        )
        inv = self.invoice(result, "INV-1")
        self.assertEqual(inv["in_scope"], "active")
        self.assertEqual(inv["remaining_debt"], Decimal("1000"))

    def test_duplicate_invoices_same_id_excluded(self):
        result = self.build(
            [
                {"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"},
                {"invoice_id": "INV-1", "customer": "A", "currency": "RUB", "amount": "1000", "due_date": "2026-11-20", "status": "ACTIVE"},
            ],
            [],
        )
        excluded = [p for p in result["per_invoice"] if p["in_scope"] == "error"]
        self.assertEqual(len(excluded), 2)


class TestSampleRun(unittest.TestCase):
    """Интеграционные тесты на реальных данных проекта (ожидаемые значения)."""

    def run_cli(self, tmp, cutoff="2026-11-30"):
        cmd = [
            sys.executable, str(HERE / "reconcile.py"),
            str(HERE / "invoices.csv"),
            str(HERE / "payments.csv"),
            cutoff,
            "--out-dir", str(HERE),
            "--out-prefix", tmp.prefix,
        ]
        proc = subprocess.run(cmd, capture_output=True, text=True)
        return proc

    def read_summary(self, tmp):
        return json.loads((tmp.path("summary.json")).read_text(encoding="utf-8"))

    def test_exit_code_and_control_sums(self):
        with WorkspaceTemp() as tmp:
            proc = self.run_cli(tmp)
            self.assertEqual(proc.returncode, 0, proc.stdout + proc.stderr)
            self.assertTrue(self.read_summary(tmp)["control_sums_ok"])

    def test_expected_totals(self):
        with WorkspaceTemp() as tmp:
            proc = self.run_cli(tmp)
            summary = self.read_summary(tmp)
            self.assertEqual(summary["invoices"]["active_totals"]["RUB"], "470000")
            self.assertEqual(summary["invoices"]["active_totals"]["EUR"], "4000")
            self.assertEqual(summary["payments"]["gross_receipts"]["RUB"], "535000")
            self.assertEqual(summary["payments"]["net_receipts"]["RUB"], "520000")
            self.assertEqual(summary["applied"]["RUB"], "365000")
            self.assertEqual(summary["applied"]["EUR"], "2000")
            self.assertEqual(summary["debt"]["RUB"], "105000")
            self.assertEqual(summary["debt"]["EUR"], "2000")
            self.assertEqual(summary["overdue"]["RUB"], "45000")
            self.assertEqual(summary["overdue"]["EUR"], "500")
            self.assertEqual(summary["overpayments"]["RUB"], "10000")
            self.assertEqual(summary["unapplied"]["total"]["RUB"], "145000")
            self.assertEqual(summary["counts"]["duplicate_payments"], 1)
            self.assertEqual(summary["counts"]["out_of_period"], 1)
            self.assertEqual(summary["counts"]["unapplied_payments"], 5)

    def test_outputs_do_not_modify_inputs(self):
        before = {
            "invoices.csv": (HERE / "invoices.csv").read_bytes(),
            "payments.csv": (HERE / "payments.csv").read_bytes(),
        }
        with WorkspaceTemp() as tmp:
            self.run_cli(tmp)
        after = {
            "invoices.csv": (HERE / "invoices.csv").read_bytes(),
            "payments.csv": (HERE / "payments.csv").read_bytes(),
        }
        self.assertEqual(before, after)

    def test_reproducibility(self):
        with WorkspaceTemp() as tmp1, WorkspaceTemp() as tmp2:
            proc1 = self.run_cli(tmp1)
            proc2 = self.run_cli(tmp2)
            self.assertEqual(proc1.returncode, 0)
            self.assertEqual(proc2.returncode, 0)
            self.assertEqual(tmp1.path("summary.json").read_bytes(), tmp2.path("summary.json").read_bytes())
            self.assertEqual(tmp1.path("reconciliation.csv").read_bytes(), tmp2.path("reconciliation.csv").read_bytes())
            self.assertEqual(tmp1.path("exceptions.csv").read_bytes(), tmp2.path("exceptions.csv").read_bytes())

    def test_different_cutoff_changes_results(self):
        """Изменение даты сверки должно менять результат (другая входная дата)."""
        with WorkspaceTemp() as tmp:
            proc = self.run_cli(tmp, cutoff="2026-11-21")
            self.assertEqual(proc.returncode, 0, proc.stdout + proc.stderr)
            summary = self.read_summary(tmp)
            self.assertEqual(summary["as_of"], "2026-11-21")
            # только 4 платежа в периоде: P01, P02, P04, P07
            self.assertEqual(summary["payments"]["unique_after_period_filter"], 4)
            # INV-103 (due 11-18 < 11-21): зачтено 50000, долг 45000, просрочено 45000
            self.assertEqual(summary["overdue"]["RUB"], "45000")
            self.assertEqual(summary["debt"]["RUB"], "240000")
            self.assertEqual(summary["applied"]["RUB"], "230000")
            # EUR: INV-107 due 2026-11-22 — после границы, просрочки нет
            self.assertEqual(summary["overdue"]["EUR"], "0")


if __name__ == "__main__":
    unittest.main()
