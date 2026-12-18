#!/usr/bin/env python3
"""Fails when a TRX test report contains skipped/not-executed tests, or no tests at all (CI must not skip integration tests)."""
import glob
import sys
import xml.etree.ElementTree as ET

paths = [p for pattern in sys.argv[1:] for p in glob.glob(pattern, recursive=True)]
if not paths:
    print("No .trx report found.", file=sys.stderr)
    sys.exit(1)
total = passed = failed = skipped = 0
for path in paths:
    for element in ET.parse(path).getroot().iter():
        if element.tag.endswith("UnitTestResult"):
            total += 1
            outcome = element.get("outcome")
            if outcome == "Passed":
                passed += 1
            elif outcome == "Failed":
                failed += 1
            else:
                skipped += 1
                print(f"NOT RUN ({outcome}): {element.get('testName')}")
print(f"tests: {total}, passed: {passed}, failed: {failed}, skipped/not run: {skipped}")
if total == 0 or skipped:
    print("FAIL: CI requires every test to run (no skips).", file=sys.stderr)
    sys.exit(1)
