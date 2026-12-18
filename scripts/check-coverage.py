#!/usr/bin/env python3
"""Fails (exit 1) when line coverage of the domain-logic scope is below the threshold (NFR-6, decision D-22).

Domain logic = entities, state machine, fee rules, fraud rules, money/ledger arithmetic and pure validation rules.
It excludes endpoints, SQL repositories, workers, HTTP adapters and Program.cs. The scope is the explicit list below:
adding a new domain class means adding it here (a file in the list that is missing from the report fails the check).

usage: check-coverage.py [--threshold 70] <coverage.cobertura.xml> [more files...]
"""
import argparse
import glob
import os
import sys
import xml.etree.ElementTree as ET

DOMAIN_FILES = [
    "Payments/PaymentState.cs",
    "Payments/Payment.cs",
    "Payments/PaymentStatus.cs",
    "Payments/InvalidTransitionException.cs",
    "Fees/FeeCalculator.cs",
    "Fraud/FraudChain.cs",
    "Wallets/MoneyAmount.cs",
    "Catalog/CatalogValidator.cs",
    "Reconciliation/ReconciliationRules.cs",
    "Reconciliation/SettlementCsv.cs",
    "Billers/ElectroCoMoney.cs",
    "Billers/ElectroCoRequestSigner.cs",
]
PREFIX = "src/PayLink.Api/"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def load(paths):
    """Returns {normalised file path: {line number: max hits}} merged over all report files."""
    files = {}
    for path in paths:
        for cls in ET.parse(path).getroot().iter("class"):
            name = cls.get("filename", "").replace("\\", "/")
            lines = files.setdefault(name, {})
            for line in cls.iter("line"):
                number, hits = int(line.get("number")), int(line.get("hits"))
                lines[number] = max(lines.get(number, 0), hits)
    return files


def find(files, relative):
    suffix = "/" + PREFIX + relative
    for name, lines in files.items():
        if name.endswith(suffix) or name == PREFIX + relative:
            return lines
    return None


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--threshold", type=float, default=70.0)
    parser.add_argument("reports", nargs="+")
    args = parser.parse_args()
    paths = [p for pattern in args.reports for p in glob.glob(pattern, recursive=True)]
    if not paths:
        print("No coverage report found.", file=sys.stderr)
        return 1
    files = load(paths)

    covered_total = lines_total = 0
    missing = []
    print(f"{'file':<45}{'covered':>9}{'lines':>7}{'%':>8}")
    for relative in DOMAIN_FILES:
        lines = find(files, relative)
        if lines is None:
            if os.path.exists(os.path.join(ROOT, PREFIX, relative)):
                print(f"{relative:<45}  no executable lines in the report (skipped)")
            else:
                missing.append(relative)  # a typo or a renamed file: fail loudly, never shrink the scope silently
            continue
        covered = sum(1 for hits in lines.values() if hits > 0)
        covered_total += covered
        lines_total += len(lines)
        pct = 100.0 * covered / len(lines) if lines else 100.0
        print(f"{relative:<45}{covered:>9}{len(lines):>7}{pct:>7.1f}%")

    if missing:
        print("Domain files listed in check-coverage.py that do not exist: " + ", ".join(missing), file=sys.stderr)
        return 1
    if lines_total == 0:
        print("Domain scope has no executable lines.", file=sys.stderr)
        return 1

    pct = 100.0 * covered_total / lines_total
    print(f"{'DOMAIN LOGIC TOTAL':<45}{covered_total:>9}{lines_total:>7}{pct:>7.1f}%  (threshold {args.threshold:.0f}%)")
    if pct < args.threshold:
        print(f"FAIL: domain-logic line coverage {pct:.1f}% is below {args.threshold:.0f}%.", file=sys.stderr)
        return 1
    print("OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
