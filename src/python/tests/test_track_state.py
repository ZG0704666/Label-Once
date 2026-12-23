import math

from studio.domain import Box
from studio.tracking import diffuse_correction, quality_assess
from studio.track_state import DriftTracker, TrackSmoother


def box(cx, cy, size=.2):
    return Box(0, cx - size / 2, cy - size / 2, cx + size / 2, cy + size / 2, 'AI')


def test_smoother_reduces_jitter_but_tracks_step():
    smooth = TrackSmoother()
    raw, filtered = [], []
    for i in range(30):
        measured = .5 + .02 * (-1 if i % 2 else 1)
        b = box(measured, .5)
        smooth.smooth(b)
        raw.append(measured)
        filtered.append((b.x1 + b.x2) / 2)
    assert sum(abs(v - .5) for v in raw) > sum(abs(v - .5) for v in filtered) * 3
    jump = TrackSmoother()
    for _ in range(9):
        jump.smooth(box(.2, .5))
    b = None
    for _ in range(4):
        b = box(.8, .5)  # 每帧都是 mask_box 产出的新对象
        jump.smooth(b)
    assert (b.x1 + b.x2) / 2 > .7  # 快速转向时不过度滞后


def test_smoother_replay_is_deterministic():
    sequence = [box(.3 + i * .01, .4 + math.sin(i) * .005) for i in range(25)]
    first, second = TrackSmoother(), TrackSmoother()
    a, b_out = [], []
    for smoother, result in ((first, a), (second, b_out)):
        for b in sequence:
            smoother.smooth(Box(0, b.x1, b.y1, b.x2, b.y2, 'AI'))
            result.append((b.x1, smoother.cx.value, smoother.cy.value))
    assert a == b_out


def test_drift_ignores_stationary_and_constant_velocity():
    for centers in ([.5] * 20, [.2 + i * .01 for i in range(20)]):
        tracker = DriftTracker()
        reasons = [tracker.update(box(cx, .5)) for cx in centers]
        assert all(r is None for r in reasons), reasons


def test_drift_detects_acceleration_and_area_trend():
    tracker = DriftTracker(window=8, center_ratio=.08)
    reasons = [tracker.update(box(.2 + .01 * i * i, .5)) for i in range(8)]
    assert '慢性漂移-位置趋势' in reasons

    tracker = DriftTracker()
    reasons = []
    for i in range(10):
        size = .2 * 1.03 ** i
        reasons.append(tracker.update(box(.5, .5, size)))
    assert '慢性漂移-面积趋势' in reasons


def test_drift_reset_after_loss():
    tracker = DriftTracker(window=8, center_ratio=.08)
    for i in range(8):
        tracker.update(box(.2 + .01 * i * i, .5))
    tracker.update(None)
    assert all(tracker.update(box(.5, .5)) is None for _ in range(10))


def test_quality_assess_keeps_sudden_judgement():
    assert quality_assess(Box(0, .1, .1, .3, .3), box(.8, .8)) == '位置突变'
    assert quality_assess(Box(0, .1, .1, .3, .3), box(.11, .1)) is None


class RecordingLabels:
    def __init__(self):
        self.saved = []

    def save(self, stem, boxes):
        self.saved.append((stem, boxes))

    def load(self, stem):
        # Simulated tracking exports: AI box recorded at the commit frame, before the user correction.
        return [Box(0, .1, .1, .3, .3, 'AI', target_id=0,
                    polygons=[[[.1, .1], [.3, .1], [.3, .3], [.1, .3]]])]


def _output(frame):
    return dict(frame=frame, image=f'frame_{frame:06d}.jpg')


def test_diffuse_correction_backfills_drift_frames():
    outputs = [_output(5), _output(6), _output(7), _output(8)]
    labels = RecordingLabels()
    changed = diffuse_correction(outputs, labels, 8, {0: [.2, .2, .4, .4]},
                                 {0: Box(0, .3, .3, .5, .5, '人工')},
                                 0, 4, set(), set())
    assert changed == 3
    saved = {stem: boxes for stem, boxes in labels.saved}
    assert set(saved) == {'frame_000005', 'frame_000006', 'frame_000007'}
    assert saved['frame_000005'][0].x1 == .125  # 0.1 + 0.1*1/4
    assert saved['frame_000006'][0].x1 == .15
    assert saved['frame_000007'][0].x1 == .175
    assert saved['frame_000005'][0].polygons[0][0][0] == .125
    assert 8 not in saved  # 修正帧本身不回写


def test_diffuse_correction_skips_manual_and_conflicts():
    outputs = [_output(5), _output(6), _output(7)]
    labels = RecordingLabels()
    changed = diffuse_correction(outputs, labels, 8, {0: [.2, .2, .4, .4]},
                                 {0: Box(0, .3, .3, .5, .5, '人工')},
                                 0, 4, {6}, {'frame_000005'})
    assert changed == 1
    assert [stem for stem, _ in labels.saved] == ['frame_000007']
    assert labels.saved[0][1][0].x1 == .175
