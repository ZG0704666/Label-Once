"""Stream full inference results to disk; keep only a bounded UI preview."""
import csv
import json
from contextlib import ExitStack


class PredictionReport:
    def __init__(self, run, limit=1000):
        self.run = run
        self.limit = limit
        self.rows, self.outputs, self.errors = [], [], []
        self.row_count = self.output_count = self.error_count = 0
        self.resources = ExitStack()

    def __enter__(self):
        try:
            self.json = self.resources.enter_context((self.run/'detections.json').open('w', encoding='utf-8'))
            self.json.write('[')
            self.csv_file = self.resources.enter_context((self.run/'detections.csv').open('w', encoding='utf-8-sig', newline=''))
            self.outputs_file = self.resources.enter_context((self.run/'outputs.jsonl').open('w', encoding='utf-8'))
            self.errors_file = self.resources.enter_context((self.run/'prediction_errors.jsonl').open('w', encoding='utf-8'))
            self.csv = None
            return self
        except Exception:
            self.resources.close()
            raise

    def add(self, row):
        payload = json.dumps(row, ensure_ascii=False, allow_nan=False)
        self.json.write((',' if self.row_count else '') + payload)
        if self.csv is None:
            self.csv = csv.DictWriter(self.csv_file, fieldnames=list(row))
            self.csv.writeheader()
        self.csv.writerow(row)
        self.row_count += 1
        if len(self.rows) < self.limit:
            self.rows.append(row)

    def output(self, path):
        self.outputs_file.write(json.dumps(str(path), ensure_ascii=False)+'\n')
        self.output_count += 1
        if len(self.outputs) < min(self.limit, 200):
            self.outputs.append(str(path))

    def error(self, image, message):
        row = dict(image=str(image), error=str(message))
        self.errors_file.write(json.dumps(row, ensure_ascii=False)+'\n')
        self.error_count += 1
        if len(self.errors) < min(self.limit, 100):
            self.errors.append(row)

    def result(self):
        return dict(outputs=self.outputs, detections=self.rows, errors=self.errors,
                    detection_count=self.row_count, output_count=self.output_count, error_count=self.error_count,
                    truncated=self.row_count > len(self.rows) or self.output_count > len(self.outputs) or self.error_count > len(self.errors),
                    detections_path=str(self.run/'detections.json'), outputs_path=str(self.run/'outputs.jsonl'),
                    errors_path=str(self.run/'prediction_errors.jsonl'))

    def __exit__(self, *exc):
        try:
            self.json.write(']\n')
        finally:
            self.resources.close()
