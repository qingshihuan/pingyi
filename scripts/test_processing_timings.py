import runpy
import unittest
from pathlib import Path


class ProcessingTimingsTests(unittest.TestCase):
    def test_only_known_durations_are_aggregated(self):
        summarize = runpy.run_path(str(Path(__file__).with_name("summarize-capture-timing.py")))["summarize_processing"]
        rows = [
            "[PingYi.CaptureTiming] id=1 stage=ocr duration_ms=10.000 total_ms=30.000",
            "[PingYi.CaptureTiming] id=2 stage=ocr duration_ms=14.000 total_ms=40.000",
            "[PingYi.CaptureTiming] id=1 stage=unrelated duration_ms=99.000 total_ms=99.000",
            "irrelevant console output",
        ]
        self.assertEqual(summarize(rows), {"ocr": {"n": 2, "p50_ms": 12.0, "p95_ms": 14.0}})
