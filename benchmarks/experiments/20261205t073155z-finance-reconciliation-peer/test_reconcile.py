#!/usr/bin/env python3
"""
test_reconcile.py — автоматические тесты программы reconcile.py.

Запуск:
    python test_reconcile.py
    или: python -m unittest test_reconcile -v

Все тесты используют временные каталоги и синтетические данные, не задевая
исходные CSV рабочего пространства.
"""

from __future__ import annotations

import csv
import contextlib
import json
import shutil
import sys
import unittest
import uuid
from datetime import date
from pathlib import Path

HERE = Path(__file__).resolve().parent
TEST_TMP = HERE / '.test_tmp'
sys.path.insert(0, str(HERE))


@contextlib.contextmanager
def temp_dir():
    TEST_TMP.mkdir(parents=True, exist_ok=True)
    d = TEST_TMP / ('t-' + uuid.uuid4().hex[:12])
    d.mkdir(parents=True)
    try:
        yield d
    finally:
        shutil.rmtree(d, ignore_errors=True)
        try:
            TEST_TMP.rmdir()
        except OSError:
            pass

import reconcile  # noqa: E402


# ---------------------------------------------------------------------------
# Вспомогательные функции
# ---------------------------------------------------------------------------

def write_csv(path: Path, header: list, rows: list) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="") as fh:
        writer = csv.writer(fh)
        writer.writerow(header)
        for row in rows:
            writer.writerow(row)


INV_HEADER = ["invoice_id", "customer", "currency", "amount", "due_date", "status"]
PAY_HEADER = ["payment_id", "date", "customer", "currency", "amount", "invoice_id"]


def run_reconcile(tmpdir: Path, invoices_rows, payments_rows, as_of="2026-11-30",
                  outdir_name="out"):
    """Запускает reconcile.py на синтетических данных; возвращает (exit_code, summary, reconciliation, exceptions)."""
    invoices_path = tmpdir / "invoices.csv"
    payments_path = tmpdir / "payments.csv"
    outdir = tmpdir / outdir_name

    write_csv(invoices_path, INV_HEADER, invoices_rows)
    write_csv(payments_path, PAY_HEADER, payments_rows)

    code = reconcile.main([str(invoices_path), str(payments_path), as_of, "--outdir", str(outdir)])

    summary = None
    if (outdir / "summary.json").exists():
        summary = json.loads((outdir / "summary.json").read_text(encoding="utf-8"))

    reconciliation = []
    rec_path = outdir / "reconciliation.csv"
    if rec_path.exists():
        with open(rec_path, "r", encoding="utf-8", newline="") as fh:
            reconciliation = list(csv.DictReader(fh))

    exceptions = []
    exc_path = outdir / "exceptions.csv"
    if exc_path.exists():
        with open(exc_path, "r", encoding="utf-8", newline="") as fh:
            exceptions = list(csv.DictReader(fh))

    return code, summary, reconciliation, exceptions


def baseline_invoices():
    return [
        ["INV-101", "ALFA", "RUB", "120000", "2026-11-20", "ACTIVE"],
        ["INV-102", "ALFA", "RUB", "80000", "2026-12-05", "ACTIVE"],
        ["INV-103", "BETA", "RUB", "95000", "2026-11-18", "ACTIVE"],
        ["INV-104", "BETA", "RUB", "40000", "2026-11-25", "ACTIVE"],
        ["INV-105", "GAMMA", "RUB", "60000", "2026-11-28", "ACTIVE"],
        ["INV-106", "GAMMA", "RUB", "50000", "2026-11-15", "CANCELLED"],
        ["INV-107", "DELTA", "EUR", "2500", "2026-11-22", "ACTIVE"],
        ["INV-108", "DELTA", "EUR", "1500", "2026-12-04", "ACTIVE"],
        ["INV-109", "EPSILON", "RUB", "30000", "2026-11-30", "ACTIVE"],
        ["INV-110", "ZETA", "RUB", "45000", "2026-12-10", "ACTIVE"],
    ]


def baseline_payments():
    return [
        ["P01", "2026-11-10", "ALFA", "RUB", "100000", "INV-101"],
        ["P02", "2026-11-21", "ALFA", "RUB", "20000", "INV-101"],
        ["P02", "2026-11-21", "ALFA", "RUB", "20000", "INV-101"],
        ["P03", "2026-11-25", "ALFA", "RUB", "90000", "INV-102"],
        ["P04", "2026-11-15", "BETA", "RUB", "50000", "INV-103"],
        ["P05", "2026-11-22", "BETA", "RUB", "45000", "INV-103"],
        ["P06", "2026-11-24", "BETA", "RUB", "40000", ""],
        ["P07", "2026-11-20", "GAMMA", "RUB", "60000", "INV-105"],
        ["P08", "2026-11-29", "GAMMA", "RUB", "-15000", "INV-105"],
        ["P09", "2026-11-25", "GAMMA", "RUB", "50000", "INV-106"],
        ["P10", "2026-11-23", "DELTA", "EUR", "2000", "INV-107"],
        ["P11", "2026-11-24", "DELTA", "RUB", "20000", "INV-107"],
        ["P12", "2026-12-01", "DELTA", "EUR", "1500", "INV-108"],
        ["P13", "2026-11-27", "ZETA", "RUB", "30000", "INV-109"],
        ["P14", "2026-11-28", "ALFA", "RUB", "5000", "INV-999"],
        ["P15", "2026-11-26", "ZETA", "RUB", "15000", "INV-110"],
        ["P16", "2026-11-30", "BETA", "RUB", "10000", "INV-104"],
    ]


# ---------------------------------------------------------------------------
# Тесты
# ---------------------------------------------------------------------------

class BaselineTest(unittest.TestCase):
    """Базовый сценарий — соответствие исходным данным."""

    @classmethod
    def setUpClass(cls):
        TEST_TMP.mkdir(parents=True, exist_ok=True)
        cls._tmp = TEST_TMP / ('baseline-' + uuid.uuid4().hex[:12])
        cls._tmp.mkdir(parents=True)
        try:
            cls.code, cls.summary, cls.reconciliation, cls.exceptions = run_reconcile(
                cls._tmp, baseline_invoices(), baseline_payments()
            )
        except Exception:
            shutil.rmtree(cls._tmp, ignore_errors=True)
            raise

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls._tmp, ignore_errors=True)
        try:
            TEST_TMP.rmdir()
        except OSError:
            pass

    def test_exit_code_zero(self):
        self.assertEqual(self.code, 0)

    def test_result_ok(self):
        self.assertTrue(self.summary["result_ok"])

    def test_counts(self):
        self.assertEqual(self.summary["counts"]["invoices_total"], 10)
        self.assertEqual(self.summary["counts"]["invoices_active"], 9)
        self.assertEqual(self.summary["counts"]["invoices_cancelled"], 1)
        self.assertEqual(self.summary["counts"]["payments_total"], 17)
        self.assertEqual(self.summary["counts"]["payments_retained"], 15)
        self.assertEqual(self.summary["counts"]["payments_duplicates"], 1)
        self.assertEqual(self.summary["counts"]["payments_conflicts"], 0)
        self.assertEqual(self.summary["counts"]["payments_after_cutoff"], 1)

    def test_rub_totals(self):
        rub = self.summary["totals_by_currency"]["RUB"]
        self.assertEqual(rub["invoice_total"], "470000")
        self.assertEqual(rub["receipts_gross"], "535000")
        self.assertEqual(rub["receipts_refunds"], "-15000")
        self.assertEqual(rub["receipts_net"], "520000")
        self.assertEqual(rub["applied"], "365000")
        self.assertEqual(rub["receivable"], "105000")
        self.assertEqual(rub["overdue"], "45000")
        self.assertEqual(rub["overpayment"], "10000")
        self.assertEqual(rub["unapplied"], "145000")

    def test_eur_totals(self):
        eur = self.summary["totals_by_currency"]["EUR"]
        self.assertEqual(eur["invoice_total"], "4000")
        self.assertEqual(eur["receipts_net"], "2000")
        self.assertEqual(eur["applied"], "2000")
        self.assertEqual(eur["receivable"], "2000")
        self.assertEqual(eur["overdue"], "500")

    def test_identities_true(self):
        for cur, v in self.summary["totals_by_currency"].items():
            self.assertTrue(v["identity_invoice_vs_applied_receivable"], cur)
            self.assertTrue(v["identity_net_vs_applied_overpayment_unapplied"], cur)

    def test_per_invoice_rows(self):
        rows = {r["invoice_id"]: r for r in self.reconciliation}
        self.assertEqual(rows["INV-101"]["applied_payments"], "120000")
        self.assertEqual(rows["INV-101"]["receivable"], "0")
        self.assertEqual(rows["INV-102"]["applied_payments"], "80000")
        self.assertEqual(rows["INV-102"]["overpayment"], "10000")
        self.assertEqual(rows["INV-102"]["receivable"], "0")
        self.assertEqual(rows["INV-103"]["applied_payments"], "95000")
        self.assertEqual(rows["INV-104"]["receivable"], "30000")
        self.assertEqual(rows["INV-104"]["is_overdue"], "YES")
        self.assertEqual(rows["INV-105"]["net_payments"], "45000")
        self.assertEqual(rows["INV-105"]["applied_payments"], "45000")
        self.assertEqual(rows["INV-105"]["receivable"], "15000")
        self.assertEqual(rows["INV-105"]["is_overdue"], "YES")
        self.assertEqual(rows["INV-106"]["status"], "CANCELLED")
        self.assertEqual(rows["INV-106"]["receivable"], "0")
        self.assertEqual(rows["INV-107"]["applied_payments"], "2000")
        self.assertEqual(rows["INV-107"]["receivable"], "500")
        self.assertEqual(rows["INV-107"]["is_overdue"], "YES")
        self.assertEqual(rows["INV-108"]["receivable"], "1500")
        self.assertEqual(rows["INV-108"]["is_overdue"], "NO")
        self.assertEqual(rows["INV-109"]["receivable"], "30000")
        self.assertEqual(rows["INV-109"]["is_overdue"], "NO")  # due_date == as_of: не просрочено
        self.assertEqual(rows["INV-110"]["receivable"], "30000")

    def test_exceptions_present(self):
        types = {e["type"] for e in self.exceptions}
        self.assertIn("duplicate", types)
        self.assertIn("after_cutoff", types)
        self.assertIn("missing_invoice_id", types)
        self.assertIn("cancelled_invoice", types)
        self.assertIn("currency_mismatch", types)
        self.assertIn("customer_mismatch", types)
        self.assertIn("unknown_invoice", types)
        self.assertIn("overpayment", types)

    def test_customer_totals(self):
        customers = self.summary["customer_totals"]
        self.assertEqual(customers["ALFA"]["RUB"]["receivable"], "0")
        self.assertEqual(customers["ALFA"]["RUB"]["overpayment"], "10000")
        self.assertEqual(customers["BETA"]["RUB"]["receivable"], "30000")
        self.assertEqual(customers["GAMMA"]["RUB"]["receivable"], "15000")
        self.assertEqual(customers["DELTA"]["EUR"]["receivable"], "2000")
        self.assertEqual(customers["EPSILON"]["RUB"]["receivable"], "30000")
        self.assertEqual(customers["ZETA"]["RUB"]["receivable"], "30000")


class DuplicateAndConflictTest(unittest.TestCase):
    def test_identical_duplicate_counted_once(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-05", "ACTIVE"],
            ], [
                ["P1", "2026-11-10", "ALFA", "RUB", "5000", "INV-1"],
                ["P1", "2026-11-10", "ALFA", "RUB", "5000", "INV-1"],
            ])
            self.assertEqual(code, 0)
            self.assertEqual(summary["counts"]["payments_duplicates"], 1)
            self.assertEqual(summary["totals_by_currency"]["RUB"]["receipts_net"], "5000")
            self.assertEqual(summary["totals_by_currency"]["RUB"]["applied"], "5000")

    def test_conflicting_id_excluded_entirely(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-05", "ACTIVE"],
            ], [
                ["P1", "2026-11-10", "ALFA", "RUB", "5000", "INV-1"],
                ["P1", "2026-11-11", "ALFA", "RUB", "7000", "INV-1"],  # конфликт
            ])
            self.assertEqual(code, 0)
            self.assertEqual(summary["counts"]["payments_conflicts"], 1)
            self.assertEqual(summary["counts"]["payments_retained"], 0)
            self.assertEqual(summary["totals_by_currency"]["RUB"]["receipts_net"], "0")
            self.assertEqual(summary["totals_by_currency"]["RUB"]["applied"], "0")
            self.assertEqual(summary["totals_by_currency"]["RUB"]["receivable"], "10000")
            self.assertTrue(any(e["type"] == "conflict" for e in exc))

    def test_conflict_all_records_excluded_not_first_copy(self):
        with temp_dir() as td:
            # даже первая запись идентификатора с конфликтом не должна учитываться
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-05", "ACTIVE"],
            ], [
                ["P1", "2026-11-10", "ALFA", "RUB", "5000", "INV-1"],
                ["P1", "2026-11-11", "ALFA", "RUB", "5000", "INV-1"],  # конфликт даты
            ])
            self.assertEqual(summary["totals_by_currency"]["RUB"]["receipts_net"], "0")


class BoundaryDatesAndRefundsTest(unittest.TestCase):
    def test_payment_on_as_of_included(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-29", "ACTIVE"],
            ], [
                ["P1", "2026-11-30", "ALFA", "RUB", "10000", "INV-1"],
            ])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["applied"], "10000")
            self.assertEqual(rub["receivable"], "0")

    def test_payment_after_as_of_excluded(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-29", "ACTIVE"],
            ], [
                ["P1", "2026-12-01", "ALFA", "RUB", "10000", "INV-1"],
            ])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["applied"], "0")
            self.assertEqual(rub["receivable"], "10000")
            self.assertEqual(summary["counts"]["payments_after_cutoff"], 1)

    def test_invoice_due_exactly_on_as_of_not_overdue(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-30", "ACTIVE"],
            ], [])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["overdue"], "0")
            self.assertEqual(rec[0]["is_overdue"], "NO")

    def test_invoice_due_before_as_of_is_overdue(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-29", "ACTIVE"],
            ], [])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["overdue"], "10000")
            self.assertEqual(rec[0]["is_overdue"], "YES")

    def test_refund_reduces_applied_not_receivable_twice(self):
        # возврат 5000 при оплате 10000: чистые поступления 5000
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "ACTIVE"],
            ], [
                ["P1", "2026-11-02", "ALFA", "RUB", "10000", "INV-1"],
                ["P2", "2026-11-03", "ALFA", "RUB", "-5000", "INV-1"],
            ])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["receipts_gross"], "10000")
            self.assertEqual(rub["receipts_refunds"], "-5000")
            self.assertEqual(rub["receipts_net"], "5000")
            self.assertEqual(rub["applied"], "5000")
            self.assertEqual(rub["receivable"], "5000")

    def test_overpayment_not_applied_to_other_invoices(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "ACTIVE"],
                ["INV-2", "ALFA", "RUB", "20000", "2026-11-02", "ACTIVE"],
            ], [
                ["P1", "2026-11-05", "ALFA", "RUB", "15000", "INV-1"],
            ])
            self.assertEqual(code, 0)
            self.assertEqual(summary["totals_by_currency"]["RUB"]["overpayment"], "5000")
            rows = {r["invoice_id"]: r for r in rec}
            self.assertEqual(rows["INV-1"]["overpayment"], "5000")
            self.assertEqual(rows["INV-1"]["receivable"], "0")
            self.assertEqual(rows["INV-2"]["receivable"], "20000")  # переплата не перенесена


class RobustnessTest(unittest.TestCase):
    def test_empty_cells_and_invalid_dates_do_not_crash(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "not-a-date", "ACTIVE"],
                ["INV-2", "", "RUB", "5000", "2026-11-01", "ACTIVE"],  # нет покупателя
                ["INV-3", "BETA", "RUB", "oops", "2026-11-01", "ACTIVE"],  # некорректная сумма
            ], [
                ["P1", "2026-11-02", "ALFA", "RUB", "", "INV-1"],  # пустая сумма
                ["P2", "2026-13-45", "ALFA", "RUB", "100", "INV-1"],  # некорректная дата
                ["P3", "2026-11-03", "ALFA", "XXX", "100", "INV-1"],  # некорректная валюта
            ])
            self.assertEqual(code, 0)
            # INV-1 принят (дата невалидна — предупреждение), INV-2 и INV-3 отклонены
            self.assertEqual(summary["counts"]["invoices_total"], 3)
            self.assertEqual(summary["counts"]["invoices_active"], 1)
            types = {e["type"] for e in exc}
            self.assertIn("warning", types)
            self.assertIn("invalid_invoice", types)
            self.assertIn("invalid_payment", types)
            self.assertTrue(summary["result_ok"])

    def test_cancelled_invoice_excluded_completely(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "CANCELLED"],
            ], [
                ["P1", "2026-11-02", "ALFA", "RUB", "10000", "INV-1"],
            ])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["invoice_total"], "0")
            self.assertEqual(rub["receivable"], "0")
            self.assertEqual(rec[0]["status"], "CANCELLED")
            self.assertTrue(any(e["type"] == "cancelled_invoice" for e in exc))

    def test_unknown_invoice_id_flagged(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "ACTIVE"],
            ], [
                ["P1", "2026-11-02", "ALFA", "RUB", "5000", "INV-999"],
            ])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["applied"], "0")
            self.assertEqual(rub["receivable"], "10000")
            self.assertTrue(any(e["type"] == "unknown_invoice" for e in exc))

    def test_customer_and_currency_mismatch(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "ACTIVE"],
                ["INV-2", "BETA", "EUR", "100", "2026-11-01", "ACTIVE"],
            ], [
                ["P1", "2026-11-02", "BETA", "RUB", "5000", "INV-1"],  # покупатель не совпадает
                ["P2", "2026-11-02", "BETA", "RUB", "100", "INV-2"],  # валюта не совпадает
            ])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["applied"], "0")
            self.assertTrue(any(e["type"] == "customer_mismatch" for e in exc))
            self.assertTrue(any(e["type"] == "currency_mismatch" for e in exc))

    def test_no_duplicate_invoice_id_kept_once(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "ACTIVE"],
                ["INV-1", "BETA", "RUB", "5000", "2026-11-01", "ACTIVE"],  # дубль
            ], [])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["invoice_total"], "10000")  # только первая запись
            self.assertEqual(summary["counts"]["invoices_active"], 1)
            self.assertTrue(any(e["type"] == "duplicate_invoice_id" for e in exc))

    def test_negative_invoice_amount_not_in_receivables(self):
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "-5000", "2026-11-01", "ACTIVE"],
            ], [])
            self.assertEqual(code, 0)
            rub = summary["totals_by_currency"]["RUB"]
            self.assertEqual(rub["invoice_total"], "0")
            self.assertTrue(any(e["type"] == "negative_invoice_amount" for e in exc))

    def test_empty_files_raise_error_without_exception(self):
        with temp_dir() as td:
            write_csv(Path(td) / "invoices.csv", INV_HEADER, [])
            write_csv(Path(td) / "payments.csv", PAY_HEADER, [])
            code = reconcile.main([str(Path(td) / "invoices.csv"), str(Path(td) / "payments.csv"), "2026-11-30"])
            self.assertEqual(code, 2)

    def test_missing_files_exit_2(self):
        with temp_dir() as td:
            code = reconcile.main([str(Path(td) / "no.csv"), str(Path(td) / "no2.csv"), "2026-11-30"])
            self.assertEqual(code, 2)

    def test_bad_as_of_date_exit_2(self):
        with temp_dir() as td:
            write_csv(Path(td) / "invoices.csv", INV_HEADER, [["INV-1", "ALFA", "RUB", "1", "2026-11-01", "ACTIVE"]])
            write_csv(Path(td) / "payments.csv", PAY_HEADER, [])
            code = reconcile.main([str(Path(td) / "invoices.csv"), str(Path(td) / "payments.csv"), "30.11.2026"])
            self.assertEqual(code, 2)

    def test_reproducibility_identical_outputs(self):
        with temp_dir() as td:
            td = Path(td)
            invoices_path = td / "invoices.csv"
            payments_path = td / "payments.csv"
            out1 = td / "out1"
            out2 = td / "out2"
            write_csv(invoices_path, INV_HEADER, baseline_invoices())
            write_csv(payments_path, PAY_HEADER, baseline_payments())
            code1 = reconcile.main([str(invoices_path), str(payments_path), "2026-11-30", "--outdir", str(out1)])
            code2 = reconcile.main([str(invoices_path), str(payments_path), "2026-11-30", "--outdir", str(out2)])
            self.assertEqual(code1, 0)
            self.assertEqual(code2, 0)
            for name in ["reconciliation.csv", "exceptions.csv", "summary.json"]:
                h1 = (out1 / name).read_bytes()
                h2 = (out2 / name).read_bytes()
                self.assertEqual(h1, h2, f"Файл {name} отличается между запусками")

    def test_identity_invariant_on_synthetic_data(self):
        # данные с разными валютами, возвратами, отменами и пустыми полями
        with temp_dir() as td:
            code, summary, rec, exc = run_reconcile(Path(td), [
                ["INV-1", "ALFA", "RUB", "10000", "2026-11-01", "ACTIVE"],
                ["INV-2", "ALFA", "RUB", "20000", "2026-11-30", "ACTIVE"],
                ["INV-3", "BETA", "EUR", "500", "2026-11-05", "ACTIVE"],
                ["INV-4", "BETA", "EUR", "1000", "2026-11-05", "CANCELLED"],
                ["INV-5", "GAMMA", "RUB", "30000", "2026-11-15", "ACTIVE"],
            ], [
                ["P1", "2026-11-02", "ALFA", "RUB", "7000", "INV-1"],
                ["P2", "2026-11-03", "ALFA", "RUB", "4000", "INV-1"],
                ["P3", "2026-11-04", "ALFA", "RUB", "12000", "INV-2"],
                ["P4", "2026-11-05", "BETA", "EUR", "500", "INV-3"],
                ["P5", "2026-11-06", "BETA", "EUR", "-200", "INV-3"],
                ["P6", "2026-11-07", "GAMMA", "RUB", "30000", "INV-5"],
                ["P7", "2026-11-08", "GAMMA", "RUB", "-10000", "INV-5"],
                ["P8", "2026-11-09", "GAMMA", "RUB", "30000", "INV-5"],
            ])
            self.assertEqual(code, 0)
            for cur, v in summary["totals_by_currency"].items():
                self.assertTrue(v["identity_invoice_vs_applied_receivable"], cur)
                self.assertTrue(v["identity_net_vs_applied_overpayment_unapplied"], cur)
            # INV-3: 500 - 200 = 300 доля EUR: applied 300, receivable 200
            rows = {r["invoice_id"]: r for r in rec}
            self.assertEqual(rows["INV-3"]["applied_payments"], "300")
            self.assertEqual(rows["INV-3"]["receivable"], "200")
            # INV-5: 30000-10000+30000 = 50000 -> переплата 20000, receivable 0
            self.assertEqual(rows["INV-5"]["overpayment"], "20000")
            self.assertEqual(rows["INV-5"]["receivable"], "0")


if __name__ == "__main__":
    unittest.main()
