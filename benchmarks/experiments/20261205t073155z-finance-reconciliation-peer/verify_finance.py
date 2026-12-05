"""Independent, repeatable audit of the model's original financial benchmark files."""

from collections import Counter, defaultdict
from datetime import date
from decimal import Decimal
from pathlib import Path
from tempfile import TemporaryDirectory
import csv
import hashlib
import json
import re
import shutil
import subprocess
import sys


HERE = Path(__file__).resolve().parent
CUTOFF = date(2026, 11, 30)
DELIVERABLES = (
    "invoices.csv", "payments.csv", "reconcile.py", "test_reconcile.py",
    "reconciliation.csv", "exceptions.csv", "summary.json", "report.md", "model-readme.md",
)
INV_FIELDS = ("invoice_id", "customer", "currency", "amount", "due_date", "status")
PAY_FIELDS = ("payment_id", "date", "customer", "currency", "amount", "invoice_id")


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def csv_file(path, fields, contents):
    with path.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream)
        writer.writerow(fields)
        writer.writerows(contents)


def file_digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def independent_baseline():
    """Recalculate the clean synthetic fixture directly from the input rows."""
    invoices = {row["invoice_id"]: row for row in rows(HERE / "invoices.csv") if row["status"] == "ACTIVE"}
    payments = {tuple(row.items()): row for row in rows(HERE / "payments.csv")
                if date.fromisoformat(row["date"]) <= CUTOFF}.values()
    totals = defaultdict(lambda: {k: Decimal(0) for k in (
        "invoice_total", "receipts_gross", "receipts_refunds", "receipts_net", "applied", "receivable",
        "overdue", "overpayment", "unapplied",
    )})
    posted = defaultdict(Decimal)
    for row in payments:
        amount = Decimal(row["amount"])
        tally = totals[row["currency"]]
        tally["receipts_gross" if amount >= 0 else "receipts_refunds"] += amount
        tally["receipts_net"] += amount
        target = invoices.get(row["invoice_id"])
        if target and (target["customer"], target["currency"]) == (row["customer"], row["currency"]):
            posted[row["invoice_id"]] += amount
        else:
            tally["unapplied"] += amount
    for identifier, row in invoices.items():
        limit, net = Decimal(row["amount"]), posted[identifier]
        tally = totals[row["currency"]]
        tally["invoice_total"] += limit
        tally["applied"] += min(limit, net)
        receivable = max(limit - net, Decimal(0))
        tally["receivable"] += receivable
        tally["overpayment"] += max(net - limit, Decimal(0))
        if date.fromisoformat(row["due_date"]) < CUTOFF:
            tally["overdue"] += receivable
    return totals


def cli(work, invoices, payments, destination):
    completed = subprocess.run(
        [sys.executable, "-B", "reconcile.py", str(invoices), str(payments), CUTOFF.isoformat(),
         "--outdir", str(destination)],
        cwd=work, capture_output=True, timeout=30, check=False,
    )
    if completed.returncode:
        raise RuntimeError(f"Model program exited with code {completed.returncode}: {completed.stderr!r}")
    return json.loads((destination / "summary.json").read_text(encoding="utf-8"))


def audit():
    assert all((HERE / name).is_file() for name in DELIVERABLES)
    with TemporaryDirectory(prefix="basalt-finance-audit-") as directory:
        work = Path(directory)
        for name in ("invoices.csv", "payments.csv", "reconcile.py", "test_reconcile.py"):
            shutil.copyfile(HERE / name, work / name)
        expected_hashes = {name: file_digest(work / name) for name in ("invoices.csv", "payments.csv")}
        tests = subprocess.run([sys.executable, "-B", "-m", "unittest", "-q", "test_reconcile"],
                               cwd=work, capture_output=True, timeout=30, check=True)
        passed = int(re.search(rb"Ran (\d+) tests?", tests.stderr)[1])
        assert passed == 29

        target = work / "baseline"
        recreated = cli(work, work / "invoices.csv", work / "payments.csv", target)
        assert recreated == json.loads((HERE / "summary.json").read_text(encoding="utf-8"))
        for name in ("reconciliation.csv", "exceptions.csv"):
            assert (target / name).read_bytes() == (HERE / name).read_bytes(), name
        assert (target / "summary.json").read_text(encoding="utf-8") == (HERE / "summary.json").read_text(encoding="utf-8")
        for kind in ("invoices", "payments"):
            sha = expected_hashes[kind + ".csv"]
            assert recreated["inputs"][kind]["sha256"] == sha == file_digest(work / (kind + ".csv"))

        expected = independent_baseline()
        measured = recreated["totals_by_currency"]
        assert expected.keys() == measured.keys()
        for currency, totals in expected.items():
            assert all(amount == Decimal(measured[currency][key]) for key, amount in totals.items())
            assert totals["invoice_total"] == totals["applied"] + totals["receivable"]
            assert totals["receipts_net"] == totals["applied"] + totals["overpayment"] + totals["unapplied"]
        exceptions = Counter(row["type"] for row in rows(target / "exceptions.csv"))
        assert exceptions == Counter({
            "overpayment": 1, "duplicate": 1, "missing_invoice_id": 1, "cancelled_invoice": 1,
            "currency_mismatch": 1, "after_cutoff": 1, "customer_mismatch": 1, "unknown_invoice": 1,
        })

        def trial(name, charge, status, payments):
            invoices_path, payments_path = work / "case-invoices.csv", work / "case-payments.csv"
            csv_file(invoices_path, INV_FIELDS, [("I", "A", "RUB", charge, "2026-11-30", status)])
            csv_file(payments_path, PAY_FIELDS,
                     [(ident, when, "A", "RUB", amount, "I") for ident, when, amount in payments])
            result = cli(work, invoices_path, payments_path, work / name)
            return result["totals_by_currency"]["RUB"], result["counts"], result["exceptions"]["by_type"]

        decimal, _, _ = trial("decimal", "0.3", "ACTIVE",
                              [("P1", "2026-11-01", "0.1"), ("P2", "2026-11-01", "0.2")])
        assert Decimal(decimal["applied"]) == Decimal("0.3")
        refund, _, _ = trial("refund", "100", "ACTIVE",
                             [("P1", "2026-11-01", "20"), ("P2", "2026-11-01", "-30")])
        unknown, _, _ = trial("unknown-status", "100", "UNDEFINED", [("P1", "2026-11-01", "50")])
        malformed, malformed_counts, malformed_types = trial(
            "malformed-conflict", "100", "ACTIVE",
            [("P", "2026-11-01", "50"), ("P", "2026-11-01", "oops")])
        future, future_counts, _ = trial("future-conflict", "100", "ACTIVE",
                                        [("P", "2026-11-01", "50"), ("P", "2026-12-01", "60")])
        assert (Decimal(malformed["applied"]), malformed_counts["payments_conflicts"]) == (50, 0)
        assert Decimal(unknown["invoice_total"]) == Decimal(100)
        assert future_counts["payments_conflicts"] == 1 and Decimal(future["applied"]) == 0
        return {
            "baseline": {
                "required_files": len(DELIVERABLES), "tests_passed": passed, "cli_exit_code": 0,
                "independently_recomputed_currency_totals": {
                    c: {k: str(v) for k, v in t.items()} for c, t in expected.items()
                },
                "identities_passed": 4, "exception_count": sum(exceptions.values()),
                "exception_counts": dict(exceptions), "input_sha256": expected_hashes,
                "csv_outputs_byte_exact": ["reconciliation.csv", "exceptions.csv"],
                "summary_equal_with_normalized_line_endings": True,
                "model_source_lines": len((HERE / "reconcile.py").read_text(encoding="utf-8-sig").splitlines()),
                "model_test_lines": len((HERE / "test_reconcile.py").read_text(encoding="utf-8-sig").splitlines()),
            },
            "additional_cases": {
                "decimal": {"applied_rub": decimal["applied"]},
                "refund_larger_than_payment": {k: refund[k] for k in ("receipts_net", "applied", "receivable")},
                "unknown_invoice_status": {"counted_as_active_rub": unknown["invoice_total"]},
                "malformed_duplicate_id": {
                    "status": "fail", "expected_applied_rub": "0", "observed_applied_rub": malformed["applied"],
                    "recorded_conflicts": malformed_counts["payments_conflicts"], "exceptions": malformed_types,
                },
                "duplicate_id_after_cutoff": {
                    "status": "policy_ambiguous", "applied_rub": future["applied"],
                    "recorded_conflicts": future_counts["payments_conflicts"],
                },
            },
        }


if __name__ == "__main__":
    print(json.dumps(audit(), ensure_ascii=True, indent=2))
