#!/usr/bin/env python3
"""
test_reconcile.py — автоматические тесты программы сверки.

Запуск:
    python test_reconcile.py
    python -m unittest test_reconcile -v

Без сторонних библиотек. Тесты используют временные CSV-файлы.
"""
import csv
import json
import os
import shutil
import sys
import unittest
import uuid

from datetime import date

import reconcile

INVOICE_HEADER = ["invoice_id", "customer", "currency", "amount", "due_date", "status"]
PAYMENT_HEADER = ["payment_id", "date", "customer", "currency", "amount", "invoice_id"]

AS_OF = date(2026, 11, 30)
HERE = os.path.dirname(os.path.abspath(__file__))
TMP_BASE = os.path.join(HERE, ".tmp-test")


def write_csv(path, header, rows):
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(header)
        for r in rows:
            w.writerow(r)


def make_tmp():
    os.makedirs(TMP_BASE, exist_ok=True)
    tmp = os.path.join(TMP_BASE, uuid.uuid4().hex)
    os.makedirs(tmp)
    return tmp


def run_on(invoice_rows, payment_rows, as_of=AS_OF, out_dir=None, tmp_root=None):
    """Создаёт временные CSV (внутри рабочей директории) и запускает сверку."""
    os.makedirs(TMP_BASE, exist_ok=True)
    tmp = os.path.join(TMP_BASE, uuid.uuid4().hex)
    os.makedirs(tmp)
    invoices_path = os.path.join(tmp, "invoices.csv")
    payments_path = os.path.join(tmp, "payments.csv")
    write_csv(invoices_path, INVOICE_HEADER, invoice_rows)
    write_csv(payments_path, PAYMENT_HEADER, payment_rows)
    out = reconcile.run(invoices_path, payments_path, as_of, out_dir or tmp)
    return out, tmp


class BaseTest(unittest.TestCase):
    def setUp(self):
        self._tmps = []

    def tearDown(self):
        if os.path.isdir(TMP_BASE):
            shutil.rmtree(TMP_BASE, ignore_errors=True)


class ParsingTests(BaseTest):
    def test_parse_iso_date_valid(self):
        self.assertEqual(reconcile.parse_iso_date("2026-11-30"), date(2026, 11, 30))

    def test_parse_iso_date_invalid(self):
        for bad in ["", "  ", "30.11.2026", "2026-11-32", "2026-2-5", "2026/11/30", "abc"]:
            self.assertIsNone(reconcile.parse_iso_date(bad), bad)

    def test_parse_amount(self):
        self.assertEqual(reconcile.parse_amount("120000"), reconcile.Decimal("120000"))
        self.assertEqual(reconcile.parse_amount("120000.50"), reconcile.Decimal("120000.50"))
        self.assertEqual(reconcile.parse_amount("120000,50"), reconcile.Decimal("120000.50"))
        self.assertEqual(reconcile.parse_amount("1 200 000"), reconcile.Decimal("1200000"))
        self.assertEqual(reconcile.parse_amount("1,200,000.50"), reconcile.Decimal("1200000.50"))
        self.assertEqual(reconcile.parse_amount("1.200.000,50"), reconcile.Decimal("1200000.50"))
        self.assertEqual(reconcile.parse_amount("-15000"), reconcile.Decimal("-15000"))
        self.assertEqual(reconcile.parse_amount("+100.00"), reconcile.Decimal("100.00"))

    def test_parse_amount_invalid(self):
        for bad in ["", "  ", "abc", "1.2.3.4.5", "1,2,3,4.5", "12-00"]:
            self.assertIsNone(reconcile.parse_amount(bad), bad)

    def test_parse_amount_negative_decimal(self):
        self.assertEqual(reconcile.parse_amount("-1 200,50"), reconcile.Decimal("-1200.50"))

    def test_empty_amount_rows_excluded(self):
        out, tmp = run_on([], [["P1", "2026-11-01", "A", "RUB", "", "INV-1"]])
        bad = [e for e in out["exceptions"] if e.exception_type == "invalid_payment_amount"]
        self.assertEqual(len(bad), 1)
        self.assertEqual(out["summary"]["counts"]["payments_used"], 0)


class DuplicateConflictTests(BaseTest):
    def test_identical_duplicate_counted_once(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-01", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"],
             ["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["counts"]["payments_used"], 1)
        self.assertEqual(
            out["summary"]["counts"]["duplicate_operations"], 1
        )
        self.assertEqual(
            out["summary"]["checks"]["RUB"]["gross_payments"], "10000.00"
        )
        invoice = [r for r in out["results"]][0]
        self.assertEqual(invoice.applied, reconcile.Decimal("10000"))
        self.assertEqual(invoice.balance, reconcile.Decimal("0"))

    def test_conflicting_id_excluded_entirely(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-01", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"],
             ["P1", "2026-11-11", "A", "RUB", "20000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["counts"]["payments_used"], 0)
        self.assertEqual(out["summary"]["counts"]["payments_conflict_ids"], 1)
        self.assertEqual(out["summary"]["checks"]["RUB"]["gross_payments"], "0.00")

    def test_duplicate_payments_same_id_different_fields_conflict(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-01", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"],
             ["P1", "2026-11-10", "A", "RUB", "10000", ""]],  # same id, different invoice
        )
        self.assertEqual(out["summary"]["counts"]["payments_conflict_ids"], 1)
        self.assertEqual(out["summary"]["checks"]["RUB"]["gross_payments"], "0.00")

    def test_identical_duplicate_same_amount_different_id_not_conflict(self):
        # разные идентификаторы — не дубли по правилам, оба считаются
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-01", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "5000", "INV-1"],
             ["P2", "2026-11-10", "A", "RUB", "5000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["checks"]["RUB"]["gross_payments"], "10000.00")


class ApplicationTests(BaseTest):
    def test_partial_payment(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "3000", "INV-1"]],
        )
        r = out["results"][0]
        self.assertEqual(r.applied, reconcile.Decimal("3000"))
        self.assertEqual(r.balance, reconcile.Decimal("7000"))
        self.assertEqual(r.overpayment, reconcile.Decimal("0"))

    def test_overpayment_separate(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "ACTIVE"],
             ["INV-2", "A", "RUB", "10000", "2026-12-10", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "12000", "INV-1"]],
        )
        r1 = out["results"][0]
        self.assertEqual(r1.overpayment, reconcile.Decimal("2000"))
        self.assertEqual(r1.applied, reconcile.Decimal("10000"))
        self.assertEqual(r1.balance, reconcile.Decimal("0"))
        # переплата НЕ зачитывается на другой счёт
        r2 = out["results"][1]
        self.assertEqual(r2.applied, reconcile.Decimal("0"))
        self.assertEqual(r2.balance, reconcile.Decimal("10000"))

    def test_negative_payment_is_return(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"],
             ["P2", "2026-11-15", "A", "RUB", "-3000", "INV-1"]],
        )
        r = out["results"][0]
        self.assertEqual(r.net_payments, reconcile.Decimal("7000"))
        self.assertEqual(r.applied, reconcile.Decimal("7000"))
        self.assertEqual(r.balance, reconcile.Decimal("3000"))
        self.assertEqual(r.overpayment, reconcile.Decimal("0"))
        self.assertEqual(out["summary"]["checks"]["RUB"]["returns"], "-3000.00")

    def test_after_as_of_date_excluded(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-12-01", "A", "RUB", "10000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["checks"]["RUB"]["gross_payments"], "0.00")
        self.assertTrue(any(e.exception_type == "after_as_of_date" for e in out["exceptions"]))
        r = out["results"][0]
        self.assertEqual(r.balance, reconcile.Decimal("10000"))

    def test_payment_on_due_date_included(self):
        # платёж ровно на дату сверки — учитывается
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "ACTIVE"]],
            [["P1", "2026-11-30", "A", "RUB", "10000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["checks"]["RUB"]["gross_payments"], "10000.00")

    def test_cancelled_invoice_not_in_ar(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "CANCELLED"]],
            [["P1", "2026-11-24", "A", "RUB", "10000", "INV-1"]],
        )
        r = out["results"][0]
        self.assertEqual(r.balance, reconcile.Decimal("0"))
        self.assertEqual(r.applied, reconcile.Decimal("0"))
        self.assertFalse(r.overdue)
        self.assertEqual(out["summary"]["counts"]["invoices_cancelled"], 1)
        self.assertEqual(out["summary"]["checks"]["RUB"]["ar_balance"], "0.00")

    def test_cancelled_invoice_payment_unallocated(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "CANCELLED"]],
            [["P1", "2026-11-24", "A", "RUB", "10000", "INV-1"]],
        )
        self.assertTrue(any(e.exception_type == "cancelled_invoice" for e in out["exceptions"]))
        self.assertEqual(out["summary"]["checks"]["RUB"]["unapplied"], "10000.00")

    def test_currency_mismatch(self):
        out, _ = run_on(
            [["INV-1", "A", "EUR", "1000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "1000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["checks"]["RUB"]["unapplied"], "1000.00")
        self.assertEqual(out["summary"]["checks"]["EUR"]["ar_balance"], "1000.00")

    def test_customer_mismatch(self):
        out, _ = run_on(
            [["INV-1", "ALFA", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "BETA", "RUB", "10000", "INV-1"]],
        )
        self.assertTrue(any(e.exception_type == "customer_mismatch" for e in out["exceptions"]))
        self.assertEqual(out["summary"]["checks"]["RUB"]["unapplied"], "10000.00")
        self.assertEqual(out["results"][0].balance, reconcile.Decimal("10000"))

    def test_unknown_invoice(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "5000", "INV-999"]],
        )
        self.assertTrue(any(e.exception_type == "unknown_invoice" for e in out["exceptions"]))
        r = out["results"][0]
        self.assertEqual(r.balance, reconcile.Decimal("10000"))

    def test_missing_invoice_reference(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "5000", ""]],
        )
        self.assertTrue(any(e.exception_type == "no_invoice_reference" for e in out["exceptions"]))
        self.assertEqual(out["summary"]["checks"]["RUB"]["unapplied"], "5000.00")

    def test_invalid_payment_date(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "30.11.2026", "A", "RUB", "5000", "INV-1"]],
        )
        self.assertEqual(out["summary"]["counts"]["payments_used"], 0)
        self.assertTrue(any(e.exception_type == "invalid_payment_date" for e in out["exceptions"]))

    def test_invalid_payment_amount(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "abc", "INV-1"]],
        )
        self.assertEqual(out["summary"]["counts"]["payments_used"], 0)
        self.assertTrue(any(e.exception_type == "invalid_payment_amount" for e in out["exceptions"]))

    def test_overdue_boundary_strict(self):
        # срок оплаты строго меньше даты сверки — просрочка
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-29", "ACTIVE"],
             ["INV-2", "A", "RUB", "10000", "2026-11-30", "ACTIVE"]],
            [],
        )
        r1, r2 = out["results"]
        self.assertTrue(r1.overdue)
        self.assertFalse(r2.overdue)  # срок == дата сверки — не просрочка

    def test_invoice_due_date_strictly_before_as_of(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-30", "ACTIVE"]],
            [],
        )
        self.assertFalse(out["results"][0].overdue)

    def test_unapplied_not_applied_to_other_invoice(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "ACTIVE"],
             ["INV-2", "A", "RUB", "10000", "2026-12-10", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "20000", "INV-1"]],
        )
        r1, r2 = out["results"]
        self.assertEqual(r1.overpayment, reconcile.Decimal("10000"))
        self.assertEqual(r2.applied, reconcile.Decimal("0"))
        self.assertEqual(r2.balance, reconcile.Decimal("10000"))

    def test_missing_payment_id_flagged_but_used(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "ACTIVE"]],
            [["", "2026-11-10", "A", "RUB", "5000", "INV-1"]],
        )
        self.assertTrue(any(e.exception_type == "missing_payment_id" for e in out["exceptions"]))
        r = out["results"][0]
        self.assertEqual(r.applied, reconcile.Decimal("5000"))

    def test_multiple_currency_separateness(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "ACTIVE"],
             ["INV-2", "A", "EUR", "1000", "2026-12-10", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"],
             ["P2", "2026-11-10", "A", "EUR", "1000", "INV-2"]],
        )
        self.assertEqual(out["summary"]["currency_totals"]["RUB"]["applied"], "10000.00")
        self.assertEqual(out["summary"]["currency_totals"]["EUR"]["applied"], "1000.00")
        self.assertEqual(out["summary"]["checks"]["RUB"]["applied"], "10000.00")
        self.assertEqual(out["summary"]["checks"]["EUR"]["applied"], "1000.00")


class InvoiceValidationTests(BaseTest):
    def test_missing_invoice_id_excluded(self):
        out, _ = run_on(
            [["", "A", "RUB", "10000", "2026-12-10", "ACTIVE"]],
            [],
        )
        self.assertEqual(out["summary"]["counts"]["invoices_valid"], 0)
        self.assertTrue(any(e.exception_type == "missing_invoice_id" for e in out["exceptions"]))

    def test_invalid_invoice_amount_excluded(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "abc", "2026-12-10", "ACTIVE"]],
            [],
        )
        self.assertEqual(out["summary"]["counts"]["invoices_valid"], 0)
        self.assertTrue(any(e.exception_type == "invalid_invoice_amount" for e in out["exceptions"]))

    def test_invalid_due_date_excluded(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "abc", "ACTIVE"]],
            [],
        )
        self.assertEqual(out["summary"]["counts"]["invoices_valid"], 0)
        self.assertTrue(any(e.exception_type == "invalid_due_date" for e in out["exceptions"]))

    def test_invalid_status_excluded(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "UNKNOWN"]],
            [],
        )
        self.assertEqual(out["summary"]["counts"]["invoices_valid"], 0)
        self.assertTrue(any(e.exception_type == "invalid_invoice_status" for e in out["exceptions"]))

    def test_duplicate_invoice_id_excluded_second(self):
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-12-10", "ACTIVE"],
             ["INV-1", "A", "RUB", "20000", "2026-12-10", "ACTIVE"]],
            [],
        )
        self.assertEqual(out["summary"]["counts"]["invoices_valid"], 1)
        self.assertTrue(any(e.exception_type == "duplicate_invoice_id" for e in out["exceptions"]))
        r = out["results"][0]
        self.assertEqual(r.invoice.amount, reconcile.Decimal("10000"))


class ChecksAndReproducibilityTests(BaseTest):
    def test_amount_conservation_identity(self):
        # контрольные суммы: чистый поток == зачтено + переплата + не распределено
        out, _ = run_on(
            [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]],
            [["P1", "2026-11-10", "A", "RUB", "12000", "INV-1"],
             ["P2", "2026-11-11", "A", "RUB", "", ""],
             ["P3", "2026-11-12", "A", "RUB", "3000", "INV-1"]],
        )
        c = out["summary"]["checks"]["RUB"]
        self.assertTrue(c["invoices_equal_applied_plus_balance"])
        self.assertTrue(c["net_equal_applied_overpayment_unapplied"])

    def test_reproducible_identical_output(self):
        tmp = make_tmp()
        invoices_path = os.path.join(tmp, "invoices.csv")
        payments_path = os.path.join(tmp, "payments.csv")
        write_csv(invoices_path, INVOICE_HEADER,
                   [["INV-1", "A", "RUB", "10000", "2026-11-20", "ACTIVE"]])
        write_csv(payments_path, PAYMENT_HEADER,
                   [["P1", "2026-11-10", "A", "RUB", "10000", "INV-1"]])
        out1 = reconcile.run(invoices_path, payments_path, AS_OF, tmp)
        with open(out1["summary_path"], encoding="utf-8") as f:
            s1 = f.read()
        out2 = reconcile.run(invoices_path, payments_path, AS_OF, tmp)
        with open(out2["summary_path"], encoding="utf-8") as f:
            s2 = f.read()
        self.assertEqual(s1, s2)


class SkewCsvShapeTests(BaseTest):
    def test_missing_required_header_column_fails(self):
        tmp = make_tmp()
        invoices_path = os.path.join(tmp, "invoices.csv")
        payments_path = os.path.join(tmp, "payments.csv")
        write_csv(invoices_path, ["invoice_id", "customer", "currency", "amount", "status"],
                   [["INV-1", "A", "RUB", "10000", "ACTIVE"]])
        write_csv(payments_path, PAYMENT_HEADER, [])
        with self.assertRaises(SystemExit):
            reconcile.run(invoices_path, payments_path, AS_OF)


class BundledSampleTests(BaseTest):
    """Тесты на конкретном данных из задания (эталонные значения)."""

    def setUp(self):
        self.dir = os.path.dirname(os.path.abspath(__file__))
        self.invoices_path = os.path.join(self.dir, "invoices.csv")
        self.payments_path = os.path.join(self.dir, "payments.csv")
        if not (os.path.exists(self.invoices_path) and os.path.exists(self.payments_path)):
            self.skipTest("исходные файлы CSV не найдены")

    def out(self):
        tmp = make_tmp()
        return reconcile.run(self.invoices_path, self.payments_path, date(2026, 11, 30), tmp)

    def test_golden_summary(self):
        out = self.out()
        s = out["summary"]
        self.assertEqual(s["as_of_date"], "2026-11-30")
        self.assertEqual(s["counts"]["invoices_total"], 10)
        self.assertEqual(s["counts"]["invoices_active"], 9)
        self.assertEqual(s["counts"]["invoices_cancelled"], 1)
        self.assertEqual(s["counts"]["payments_used"], 15)
        self.assertTrue(s["all_checks_pass"])

        rub = s["checks"]["RUB"]
        self.assertEqual(rub["gross_payments"], "535000.00")
        self.assertEqual(rub["returns"], "-15000.00")
        self.assertEqual(rub["net_payments"], "520000.00")
        self.assertEqual(rub["applied"], "365000.00")
        self.assertEqual(rub["overpayment"], "10000.00")
        self.assertEqual(rub["unapplied"], "145000.00")
        self.assertEqual(rub["ar_balance"], "105000.00")
        self.assertEqual(rub["active_invoice_total"], "470000.00")

        eur = s["checks"]["EUR"]
        self.assertEqual(eur["net_payments"], "2000.00")
        self.assertEqual(eur["applied"], "2000.00")
        self.assertEqual(eur["ar_balance"], "2000.00")

        self.assertEqual(s["currency_totals"]["RUB"]["overdue_balance"], "45000.00")
        self.assertEqual(s["currency_totals"]["EUR"]["overdue_balance"], "500.00")

    def test_golden_exceptions(self):
        out = self.out()
        types = [e.exception_type for e in out["exceptions"]]
        for expected in ["duplicate_operation", "after_as_of_date", "no_invoice_reference",
                         "cancelled_invoice", "currency_mismatch", "customer_mismatch",
                         "unknown_invoice"]:
            self.assertIn(expected, types)

    def test_golden_reconciliation(self):
        out = self.out()
        by_id = {r.invoice.invoice_id: r for r in out["results"]}
        self.assertEqual(by_id["INV-101"].balance, reconcile.Decimal("0"))
        self.assertEqual(by_id["INV-102"].overpayment, reconcile.Decimal("10000"))
        self.assertEqual(by_id["INV-104"].balance, reconcile.Decimal("30000"))
        self.assertEqual(by_id["INV-105"].balance, reconcile.Decimal("15000"))
        self.assertTrue(by_id["INV-105"].overdue)
        self.assertEqual(by_id["INV-107"].balance, reconcile.Decimal("500"))
        self.assertTrue(by_id["INV-107"].overdue)
        self.assertEqual(by_id["INV-108"].balance, reconcile.Decimal("1500"))
        self.assertEqual(by_id["INV-109"].balance, reconcile.Decimal("30000"))
        self.assertEqual(by_id["INV-110"].balance, reconcile.Decimal("30000"))
        self.assertEqual(by_id["INV-106"].balance, reconcile.Decimal("0"))  # cancelled
        # INV-109 просроченности нет (срок == дата сверки)
        self.assertFalse(by_id["INV-109"].overdue)


if __name__ == "__main__":
    unittest.main()

