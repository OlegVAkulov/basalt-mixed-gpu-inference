"""Check a generated finance workspace without changing it."""

import argparse
import csv
from decimal import Decimal
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile


CUTOFF = "2026-11-30"
REQUIRED = (
    "invoices.csv", "payments.csv", "reconcile.py", "test_reconcile.py",
    "reconciliation.csv", "exceptions.csv", "summary.json", "report.md", "README.md",
)
EXCEPTIONS = {
    "overpayment", "duplicate", "missing_invoice_id", "cancelled_invoice",
    "currency_mismatch", "after_cutoff", "customer_mismatch", "unknown_invoice",
}
EXCEPTION_ALIASES = {
    "duplicate_payment": "duplicate",
    "duplicate_operation": "duplicate",
    "cancelled_invoice_payment": "cancelled_invoice",
    "after_as_of_date": "after_cutoff",
    "out_of_period_payment": "after_cutoff",
    "no_invoice_reference": "missing_invoice_id",
    "unknown_invoice_id": "unknown_invoice",
    "conflicting_identifier": "conflict",
    "conflicting_payment_id": "conflict",
}
SPLIT_TOTAL_FIELDS = {
    "invoice_total": ("invoices", "active_totals"),
    "receipts_gross": ("payments", "gross_receipts"),
    "receipts_refunds": ("payments", "refunds"),
    "receipts_net": ("payments", "net_receipts"),
    "applied": ("applied",),
    "receivable": ("debt",),
    "overdue": ("overdue",),
    "overpayment": ("overpayments",),
    "unapplied": ("unapplied", "total"),
}
PEER_TOTAL_FIELDS = {
    "invoice_total": ("active_invoice_total",),
    "receipts_gross": ("gross_all", "gross_payments"),
    "receipts_refunds": ("returns_all", "returns"),
    "receipts_net": ("net_all", "net_payments"),
    "applied": ("applied",),
    "receivable": ("ar_balance",),
    "overdue": ("overdue_balance",),
    "overpayment": ("overpayment",),
    "unapplied": ("unapplied_total", "unapplied"),
}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read_csv(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def input_matches_prompt(workspace, prompt):
    blocks = re.findall(r"```csv\n(.*?)\n```", prompt.read_text(encoding="utf-8-sig"), re.S)
    return {name: read_csv(workspace / name) == list(csv.DictReader(block.splitlines()))
            for name, block in zip(("invoices.csv", "payments.csv"), blocks, strict=True)}


def currency_totals(summary):
    if "totals_by_currency" in summary:
        return summary["totals_by_currency"]
    if "currency_totals" in summary:
        return {currency: {metric: next((totals[key] for key in fields if key in totals), None)
                           for metric, fields in PEER_TOTAL_FIELDS.items()}
                for currency, totals in summary["currency_totals"].items()}
    split = {}
    for metric, path in SPLIT_TOTAL_FIELDS.items():
        field = summary
        for key in path:
            field = field[key]
        split[metric] = field
    currencies = set().union(*(field.keys() for field in split.values()))
    return {currency: {metric: field.get(currency, "0") for metric, field in split.items()}
            for currency in currencies}


def evaluate_report(path, expected):
    currencies = currency_totals(json.loads(path.read_text(encoding="utf-8-sig")))
    differences = []
    for currency, totals in expected.items():
        for key, amount in totals.items():
            value = (currencies.get(currency) or {}).get(key)
            if value is None or Decimal(str(value)) != Decimal(amount):
                differences.append((currency, key, amount, value))
    identities = []
    for currency in currencies.keys() & expected.keys():
        totals = currencies[currency]
        m = {key: Decimal(str(value)) for key, value in totals.items()
             if key in expected[currency] and value is not None}
        if m.keys() != expected[currency].keys():
            continue
        identities.append(m["invoice_total"] == m["applied"] + m["receivable"])
        identities.append(m["receipts_net"] == m["applied"] + m["overpayment"] + m["unapplied"])
    return {"currency_differences": differences, "unexpected_currencies": sorted(currencies.keys() - expected.keys()),
            "identities_passed": sum(identities)}


def exception_categories(path):
    kinds = {(row.get("type") or row["exception_type"]).lower() for row in read_csv(path)}
    return {EXCEPTION_ALIASES.get(kind, kind) for kind in kinds}


def run_copy(python, work, *args):
    return subprocess.run([python, "-B", *args], cwd=work, capture_output=True,
                          text=True, encoding="utf-8", errors="replace", timeout=60)


def audit(workspace, reference, prompt, python):
    files = {name: workspace / name for name in REQUIRED}
    archived_readme = workspace / "model-readme.md"
    if archived_readme.is_file():
        files["README.md"] = archived_readme
    result = {
        "required_files": {name: path.is_file() for name, path in files.items()},
        "source_sha256": {name: digest(path) for name, path in files.items() if path.is_file()},
    }
    inputs = ("invoices.csv", "payments.csv")
    if not all(result["required_files"][name] for name in (*inputs, "reconcile.py")):
        return result
    expected = json.loads(reference.read_text(encoding="utf-8"))["baseline"]["independently_recomputed_currency_totals"]
    result["input_rows_match_prompt"] = input_matches_prompt(workspace, prompt)
    if result["required_files"]["summary.json"]:
        result["delivered_summary"] = evaluate_report(workspace / "summary.json", expected)
    with tempfile.TemporaryDirectory(prefix="finance-pair-audit-") as directory:
        run = Path(directory)
        for name in (*inputs, "reconcile.py"):
            shutil.copyfile(workspace / name, run / name)
        if result["required_files"]["test_reconcile.py"]:
            shutil.copyfile(workspace / "test_reconcile.py", run / "test_reconcile.py")
            tests = run_copy(python, run, "-m", "unittest", "-q", "test_reconcile")
            count = re.search(r"Ran (\d+) tests?", tests.stdout + tests.stderr)
            result["generated_tests"] = {"exit": tests.returncode, "count": int(count[1]) if count else None}
        cli = run_copy(python, run, "reconcile.py", "invoices.csv", "payments.csv", CUTOFF)
        result["baseline_cli_exit"] = cli.returncode
        if cli.returncode != 0:
            return result
        result["recomputed_summary"] = evaluate_report(run / "summary.json", expected)
        categories = exception_categories(run / "exceptions.csv")
        result["expected_exception_categories_found"] = len(categories & EXCEPTIONS)
        result["missing_exception_categories"] = sorted(EXCEPTIONS - categories)
        result["matching_output_csv"] = [name for name in ("reconciliation.csv", "exceptions.csv")
                                         if result["required_files"][name]
                                         and (run / name).read_bytes() == (workspace / name).read_bytes()]
        result["input_bytes_unchanged"] = all(digest(run / name) == result["source_sha256"][name]
                                               for name in inputs)
        case = run / "case"
        case.mkdir()
        (case / "invoices.csv").write_text(
            "invoice_id,customer,currency,amount,due_date,status\nI,A,RUB,100,2026-11-30,ACTIVE\n",
            encoding="utf-8", newline="\n")
        (case / "payments.csv").write_text(
            "payment_id,date,customer,currency,amount,invoice_id\nP,2026-11-01,A,RUB,50,I\n"
            "P,2026-11-01,A,RUB,oops,I\n", encoding="utf-8", newline="\n")
        negative = run_copy(python, case, str(run / "reconcile.py"), "invoices.csv", "payments.csv", CUTOFF)
        negative_result = {"exit": negative.returncode}
        if negative.returncode == 0:
            report = json.loads((case / "summary.json").read_text(encoding="utf-8-sig"))
            rub = currency_totals(report).get("RUB", {})
            posted = Decimal(str(rub.get("applied", 0)))
            categories = exception_categories(case / "exceptions.csv")
            negative_result.update(observed_applied_rub=str(posted), expected_applied_rub="0",
                                   conflict_recorded="conflict" in categories,
                                   passed=posted == 0 and "conflict" in categories)
        result["malformed_duplicate"] = negative_result
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("workspace", type=Path)
    parser.add_argument("--python", default=sys.executable)
    parser.add_argument("--reference", type=Path, default=Path(__file__).with_name("reference-verification.json"))
    parser.add_argument("--prompt", type=Path)
    args = parser.parse_args()
    prompt = args.prompt or args.workspace / "prompt.md"
    if args.prompt is None and not prompt.is_file():
        prompt = args.workspace / "Промпт_02_Финансовая_сверка.md"
    print(json.dumps(audit(args.workspace, args.reference, prompt, args.python), indent=2))
