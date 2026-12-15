import csv
import json

import pytest

from studio.prediction_output import PredictionReport


def test_large_prediction_stream_has_bounded_preview_and_complete_disk_outputs(tmp_path):
    with PredictionReport(tmp_path, limit=8) as report:
        for i in range(1000):
            report.add(dict(image=f'{i}.jpg', name='目标', score=.9))
            report.output(str(tmp_path/f'{i}.jpg'))
            report.error(str(i), 'corrupt')
        result = report.result()
        assert result['truncated']
        assert result['detection_count'] == result['output_count'] == result['error_count'] == 1000
        assert len(result['detections']) == len(result['outputs']) == len(result['errors']) == 8
    rows = json.loads((tmp_path/'detections.json').read_text(encoding='utf-8'))
    assert len(rows) == 1000 and rows[-1]['image'] == '999.jpg'
    with (tmp_path/'detections.csv').open(encoding='utf-8-sig', newline='') as stream:
        assert len(list(csv.DictReader(stream))) == 1000
    assert len((tmp_path/'outputs.jsonl').read_text(encoding='utf-8').splitlines()) == 1000


def test_cancelled_prediction_keeps_valid_partial_report(tmp_path):
    with pytest.raises(InterruptedError), PredictionReport(tmp_path) as report:
        report.add(dict(image='a.png'))
        raise InterruptedError('cancelled')
    assert json.loads((tmp_path/'detections.json').read_text(encoding='utf-8')) == [dict(image='a.png')]
