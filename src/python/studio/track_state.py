"""会话内跟踪稳定性工具：One-Euro 轨迹平滑 + 慢性漂移趋势检测。

两个类都不依赖 torch/ultralytics，可在单元测试中直接使用。有状态的滤波器
不写进 manifest：跟踪恢复时 checkpoint 之前的帧会逐帧重放（tracking.py 的
deterministic memory replay），状态随重放自然重建，保证续跑结果一致。
"""
from __future__ import annotations

import math
from collections import deque


class _Axis:
    """单标量 One-Euro 滤波：慢速时强平滑、快速转向时自动跟随。"""

    def __init__(self, min_cutoff=.6, beta=0.05, d_cutoff=1.0):
        self.min_cutoff, self.beta, self.d_cutoff = min_cutoff, beta, d_cutoff
        self.value = self.velocity = 0.0
        self.ready = False

    def update(self, measurement, dt=1.0):
        if not math.isfinite(measurement) or dt <= 0:
            return self.value if self.ready else 0.0
        if not self.ready:
            self.ready = True
            self.value, self.velocity = measurement, 0.0
            return self.value
        derivative = (measurement - self.value) / dt
        # alpha = cutoff / (cutoff + 1/dt)：cutoff 越小平滑越强，速度越大 cutoff 越高、跟随越快。
        rate = 1.0 / dt
        self.velocity += (self.d_cutoff / (self.d_cutoff + rate)) * (derivative - self.velocity)
        cutoff = self.min_cutoff + self.beta * abs(self.velocity)
        self.value += (cutoff / (cutoff + rate)) * (measurement - self.value)
        return self.value

    def reset(self):
        self.value = self.velocity = 0.0
        self.ready = False


class TrackSmoother:
    """只平滑框中心，宽高保持原值。

    宽高不滤波是刻意的：面积突变/漂移判定依赖几何尺度，若连宽高也做低通，
    滤波滞后会把“真实尺度变化”抹平，反而漏掉面积突变类漂移。
    polygons 仍取原始 mask，保证轮廓贴合，平滑只影响框与重锚用的 prompt。
    """

    def __init__(self, min_cutoff=.6, beta=0.05, d_cutoff=1.0):
        self.cx = _Axis(min_cutoff, beta, d_cutoff)
        self.cy = _Axis(min_cutoff, beta, d_cutoff)

    def smooth(self, box, dt=1.0):
        cx = (box.x1 + box.x2) / 2
        cy = (box.y1 + box.y2) / 2
        nx, ny = self.cx.update(cx, dt), self.cy.update(cy, dt)
        half_w, half_h = (box.x2 - box.x1) / 2, (box.y2 - box.y1) / 2
        box.x1, box.x2 = nx - half_w, nx + half_w
        box.y1, box.y2 = ny - half_h, ny + half_h
        return box

    def reset(self):
        self.cx.reset()
        self.cy.reset()


def _iou(a, b):
    inter = max(0, min(a[2], b[2]) - max(a[0], b[0])) * max(0, min(a[3], b[3]) - max(a[1], b[1]))
    area_a = max(1e-9, (a[2] - a[0]) * (a[3] - a[1]))
    area_b = max(1e-9, (b[2] - b[0]) * (b[3] - b[1]))
    return inter / max(1e-9, area_a + area_b - inter)


class DriftTracker:
    """捕捉“每帧都没超突变阈值、但一直朝同一方向偏”的慢性漂移。

    单帧几何突变由 quality_reason 负责；这里用三种持续信号：
      1. 相对前两帧匀速外推的残差（持续同向偏离）；
      2. 连续帧 IoU 均值过低（mask 形状持续不稳）；
      3. 连续帧面积单调增/减（mask 持续膨胀/收缩）。
    三者任一持续满足即返回原因字符串，交由跟踪循环按“漂移即暂停”处理。
    """

    def __init__(self, window=12, center_ratio=.35, area_slope=.04, min_iou=.5):
        self.window = max(4, int(window))
        self.center_ratio = float(center_ratio)
        self.area_slope = float(area_slope)
        self.min_iou = float(min_iou)
        self.previous = None      # 上一帧原始 (x1,y1,x2,y2)
        self.prev_center = None   # 上上帧中心 (cx,cy)
        self.innovations = deque(maxlen=self.window)
        self.ious = deque(maxlen=self.window)
        self.areas = deque(maxlen=self.window)

    @staticmethod
    def _center(box):
        return ((box[0] + box[2]) / 2, (box[1] + box[3]) / 2)

    @staticmethod
    def _area(box):
        return max(1e-9, (box[2] - box[0]) * (box[3] - box[1]))

    def update(self, box):
        """用当前帧原始框更新趋势；返回慢性漂移原因或 None。"""
        if box is None:
            self.reset()
            return None
        current = (float(box.x1), float(box.y1), float(box.x2), float(box.y2))
        cx, cy = self._center(current)
        area = self._area(current)
        if self.previous is not None:
            self.ious.append(_iou(self.previous, current))
            self.areas.append(math.log(area / self._area(self.previous)))
            if self.prev_center is not None:
                scale = math.sqrt(area)
                ex = 2 * self.prev_center[0] - self._center(self.previous)[0]
                ey = 2 * self.prev_center[1] - self._center(self.previous)[1]
                self.innovations.append(((cx - ex) / scale, (cy - ey) / scale))
        self.prev_center = self._center(self.previous) if self.previous is not None else None
        self.previous = current

        n = max(4, self.window // 2)
        if len(self.innovations) < n:
            return None
        recent = list(self.innovations)[-n:]
        # 持续同向偏离匀速预测：任一轴上 n 帧同号且平均幅度超阈值。
        for axis in (0, 1):
            values = [item[axis] for item in recent]
            if (all(v >= 0 for v in values) or all(v <= 0 for v in values)) and \
                    sum(abs(v) for v in values) / n > self.center_ratio:
                return '慢性漂移-位置趋势'
        if sum(list(self.ious)[-n:]) / n < self.min_iou:
            return '慢性漂移-形状不稳'
        if abs(sum(list(self.areas)[-n:]) / n) > self.area_slope:
            return '慢性漂移-面积趋势'
        return None

    def reset(self):
        self.previous = self.prev_center = None
        self.innovations.clear()
        self.ious.clear()
        self.areas.clear()
