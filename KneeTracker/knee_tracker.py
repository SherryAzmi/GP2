"""Knee Tracker: a side app to check that a webcam can measure the body well enough for the VR games.
At start you pick one of three modes:
  1  Knees only   both knee angles, with accuracy checks
  2  Full body    both knees plus hips, ankles, elbows, shoulders and trunk lean
  3  Hands        both hands: how much each finger bends and how open each hand is
Models: RTMPose and RTMDet through rtmlib (github.com/Tau-J/rtmlib), run on the CPU. RTMPose measured clearly better
than MediaPipe on test footage.

Run run.bat (or the packaged KneeTracker.exe), or:  python knee_tracker.py [--camera 0] [--video file.mp4] [--app-mode knee]
Knees and body: put the camera at the patient's side, about hip height, 2-3 m away, with the whole body in view. A knee
bends in the body's side plane, so one camera sees it properly only from the side; from the front the bend points at
the lens and cannot be measured. If the camera can't be exactly at the side, press Y to tell the app its angle.
Hands: hands 40-80 cm from the camera; the screen is a mirror, so your left hand shows on the left.
Knees and body also send both knee angles, and where each leg is in the picture, to Unity on this PC
(UDP port 5065, CameraPoseJoints).

Keys:  M  back to the menu     R  start / stop recording to CSV     N  next camera     C  clear     Q  quit
Knees and body only:  Y  camera angle from the patient's front (90 = side)    L  which knee the check uses
       0 / 4 / 9  check against a real 0 / 45 / 90 degree knee: hold the knee there (measured with a protractor),
       press the key and stay still for 2 s.
"""
import argparse
import collections
import csv
import datetime
import math
import json
import os
import socket
import statistics
import sys
import threading
import time

os.environ["OPENCV_VIDEOIO_MSMF_ENABLE_HW_TRANSFORMS"] = "0"  # before cv2 loads: otherwise MSMF cameras take long to open

import cv2
import numpy as np

# Halpe-26 keypoints from RTMPose, in order.
LANDMARKS = ["nose", "left_eye", "right_eye", "left_ear", "right_ear", "left_shoulder", "right_shoulder", "left_elbow",
             "right_elbow", "left_wrist", "right_wrist", "left_hip", "right_hip", "left_knee", "right_knee", "left_ankle",
             "right_ankle", "head", "neck", "mid_hip", "left_big_toe", "right_big_toe", "left_small_toe",
             "right_small_toe", "left_heel", "right_heel"]
SIDES = ("Left", "Right")
KNEES = {"Left": (11, 13, 15), "Right": (12, 14, 16)}  # hip, knee, ankle
# Other joints: name -> (a, joint, c) per side, and whether 0 means straight (True) or folded closed (False).
JOINTS = {"Hip": ({"Left": (5, 11, 13), "Right": (6, 12, 14)}, True),
          "Ankle": ({"Left": (13, 15, 20), "Right": (14, 16, 21)}, False),
          "Elbow": ({"Left": (5, 7, 9), "Right": (6, 8, 10)}, True),
          "Shoulder": ({"Left": (11, 5, 7), "Right": (12, 6, 8)}, False)}
BONES = [(0, 1), (0, 2), (1, 3), (2, 4), (17, 18), (18, 19), (5, 6), (5, 7), (7, 9), (6, 8), (8, 10), (5, 11), (6, 12),
         (11, 12), (15, 24), (15, 20), (20, 22), (16, 25), (16, 21), (21, 23)]
LEG_BONES = [(11, 12), (15, 24), (15, 20), (20, 22), (16, 25), (16, 21), (21, 23)]
LEG_POINTS = {"Left": (13, 15, 20, 22, 24), "Right": (14, 16, 21, 23, 25)}  # what swaps when the model mixes the legs up

# 21 hand keypoints: 0 wrist, then 4 per finger from the knuckle out to the tip.
FINGERS = {"Thumb": (1, 2, 3, 4), "Index": (5, 6, 7, 8), "Middle": (9, 10, 11, 12), "Ring": (13, 14, 15, 16),
           "Pinky": (17, 18, 19, 20)}
FINGER_COLOURS = {"Thumb": (80, 120, 250), "Index": (60, 210, 240), "Middle": (90, 220, 90), "Ring": (240, 170, 70),
                  "Pinky": (220, 110, 200)}
FINGER_MAX_BEND = {"Thumb": 150.0, "Index": 260.0, "Middle": 260.0, "Ring": 260.0, "Pinky": 260.0}  # full fist, degrees
OPEN_RATIO, FIST_RATIO = 1.9, 0.95  # fingertip-to-wrist distance in palm lengths, open hand and fist

# Models, as rtmlib publishes them: (file name, download address, input size). The packaged app carries the files.
MODELS = {
    "body_find": ("yolox_tiny_8xb8-300e_humanart-6f3252f9.onnx",
                  "https://download.openmmlab.com/mmpose/v1/projects/rtmposev1/onnx_sdk/yolox_tiny_8xb8-300e_humanart-6f3252f9.zip",
                  (416, 416)),
    "body_pose": ("rtmpose-m_simcc-body7_pt-body7-halpe26_700e-256x192-4d3e73dd_20230605.onnx",
                  "https://download.openmmlab.com/mmpose/v1/projects/rtmposev1/onnx_sdk/rtmpose-m_simcc-body7_pt-body7-halpe26_700e-256x192-4d3e73dd_20230605.zip",
                  (192, 256)),
    "hand_find": ("rtmdet_nano_8xb32-300e_hand-267f9c8f.onnx",
                  "https://download.openmmlab.com/mmpose/v1/projects/rtmposev1/onnx_sdk/rtmdet_nano_8xb32-300e_hand-267f9c8f.zip",
                  (320, 320)),
    "hand_pose": ("rtmpose-m_simcc-hand5_pt-aic-coco_210e-256x256-74fb594_20230320.onnx",
                  "https://download.openmmlab.com/mmpose/v1/projects/rtmposev1/onnx_sdk/rtmpose-m_simcc-hand5_pt-aic-coco_210e-256x256-74fb594_20230320.zip",
                  (256, 256)),
}

APP_MODES = {"knee": "Knees only", "body": "Full body", "hands": "Hands & fingers"}
WINDOW = "Knee Tracker"
CANVAS_W, CANVAS_H, PANEL_W = 1280, 720, 400
GRAPH_SECONDS, GRAPH_MAX = 10.0, 140.0
FILTER_MIN_CUTOFF = 1.5  # One Euro filter, tuned on the test footage: lower = calmer when still
FILTER_BETA = 0.05       # higher = less delay when moving
GOOD_SCORE = 0.6
MIN_SCORE = 0.3
JUMP_DEGREES_PER_SECOND = 600.0  # faster than a knee can move: a tracking glitch
LOST_SECONDS = 0.5
CHECK_SECONDS = 2.0
CAMERA_ANGLES = (90, 75, 60, 45)
MAX_CAMERAS = 6
TRACKER_NAME = "rtmpose-m-halpe26"
UNITY_PORT = 5065        # CameraPoseJoints in the Unity games listens here
FROZEN = getattr(sys, "frozen", False)
HERE = os.path.dirname(sys.executable if FROZEN else os.path.abspath(__file__))  # recordings go next to the app
RESOURCES = getattr(sys, "_MEIPASS", HERE)                                        # bundled models, when packaged

GREEN, YELLOW, RED = (90, 220, 90), (60, 210, 240), (80, 80, 240)
WHITE, GREY, DARK = (240, 240, 240), (150, 150, 150), (32, 30, 28)
BLUE, ORANGE = (240, 170, 70), (70, 150, 250)
SIDE_COLOURS = {"Left": ORANGE, "Right": BLUE}


def model_path(name):
    """The bundled model file if there is one, otherwise its address (rtmlib downloads and caches it)."""
    file, url, _ = MODELS[name]
    local = os.path.join(RESOURCES, "models", file)
    return local if os.path.exists(local) else url


def flexion(a, joint, c):
    """Bend at a joint in degrees, 0 = straight; for the knee, the same sum as JointAngleCalculator."""
    first = np.subtract(a, joint)
    second = np.subtract(c, joint)
    size = np.linalg.norm(first) * np.linalg.norm(second)
    if size == 0:
        return 0.0
    return 180.0 - math.degrees(math.acos(float(np.clip(np.dot(first, second) / size, -1.0, 1.0))))


def keep_legs_apart(points, scores, previous):
    """In a side view the model can swap left and right from frame to frame: follow each leg by where it was."""
    if previous is None:
        return points, scores
    left, right = list(LEG_POINTS["Left"]), list(LEG_POINTS["Right"])
    same = np.linalg.norm(points[left] - previous[left]) + np.linalg.norm(points[right] - previous[right])
    swapped = np.linalg.norm(points[left] - previous[right]) + np.linalg.norm(points[right] - previous[left])
    if swapped < same * 0.7:
        points, scores = points.copy(), scores.copy()
        points[left + right] = points[right + left]
        scores[left + right] = scores[right + left]
    return points, scores


class OneEuroFilter:
    """Smooths hard when the value is still and hardly at all when it moves fast, so a kick isn't delayed."""

    def __init__(self):
        self.value = None
        self.speed = 0.0

    @staticmethod
    def _alpha(cutoff, dt):
        r = 2.0 * math.pi * cutoff * dt
        return r / (r + 1.0)

    def __call__(self, value, dt):
        if self.value is None:
            self.value = value
            return value
        self.speed += self._alpha(1.0, dt) * ((value - self.value) / dt - self.speed)
        self.value += self._alpha(FILTER_MIN_CUTOFF + FILTER_BETA * abs(self.speed), dt) * (value - self.value)
        return self.value


class Knee:
    """One knee's filtered angle, history and quality numbers."""

    def __init__(self):
        self.history = collections.deque()  # (time, raw, smoothed)
        self.filter = OneEuroFilter()
        self.smoothed = None
        self.last = None                    # (time, raw)
        self.clear()

    def clear(self):
        self.lowest = self.highest = None
        self.frames = self.seen = self.jumps = 0

    def restart(self):
        """After the camera angle changes: old values can't be compared with new ones."""
        self.history.clear()
        self.filter = OneEuroFilter()
        self.last = None

    def add(self, now, raw):
        self.seen += 1
        if self.last and now - self.last[0] > LOST_SECONDS:
            self.filter = OneEuroFilter()
            self.last = None
        dt = max(now - self.last[0], 1e-3) if self.last else 1.0 / 30.0
        if self.last and abs(raw - self.last[1]) / dt > JUMP_DEGREES_PER_SECOND:
            self.jumps += 1
        self.smoothed = self.filter(raw, dt)
        self.last = (now, raw)
        self.history.append((now, raw, self.smoothed))
        self.lowest = self.smoothed if self.lowest is None else min(self.lowest, self.smoothed)
        self.highest = self.smoothed if self.highest is None else max(self.highest, self.smoothed)

    def trim(self, now):
        while self.history and now - self.history[0][0] > GRAPH_SECONDS:
            self.history.popleft()

    def jitter(self, now):
        """Spread of the angle over the last 2 s: only meaningful while the leg is still."""
        recent = [h[2] for h in self.history if now - h[0] <= 2.0]
        return statistics.pstdev(recent) if len(recent) > 5 else None


class Recorder:
    """One CSV per recording, in the Recordings folder next to the app."""

    def __init__(self):
        self.writer = None
        self.file = None
        self.path = None

    def toggle(self, prefix, header, path=None):
        if self.writer:
            self.file.close()
            self.writer = self.file = None
            print("Saved", self.path)
            return
        folder = os.path.join(HERE, "Recordings")
        os.makedirs(folder, exist_ok=True)
        self.path = path or os.path.join(folder, datetime.datetime.now().strftime(f"{prefix}_%Y%m%d_%H%M%S.csv"))
        self.file = open(self.path, "w", newline="")
        self.writer = csv.writer(self.file)
        self.writer.writerow(header)

    def row(self, values):
        if self.writer:
            self.writer.writerow(values)


class UnitySender:
    """Sends both knee angles to the Unity games on this PC. Fire and forget: nothing breaks if Unity isn't running."""

    def __init__(self, port=UNITY_PORT, video=False):
        self.video = video  # a recorded file: Unity must not count it as a measurement of the patient
        self.address = ("127.0.0.1", port)
        self.socket = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

    def send(self, reading, tracker=None):
        """The filtered angle per knee, or -1 when the camera can't use that leg (Unity then holds the last pose).
        With a tracker also how the camera stands, and how many pictures were taken and showed each knee: Unity takes
        the difference between two packets, so lost packets do not matter.
        A usable leg also sends where it is in the picture, as <side>_leg: hip x, y, knee x, y, ankle x, y, each 0..1.
        The AR check-up uses those to place the bones on the leg."""
        packet = {"video": True} if self.video else {}
        if tracker:
            packet.update(tracker=TRACKER_NAME, camera_angle=tracker.camera_angle, frames=tracker.frames,
                          left_seen=tracker.seen["Left"], right_seen=tracker.seen["Right"])
        for side in SIDES:
            knee = reading["knees"][side] if reading else None
            usable = bool(knee and knee["usable"])
            packet[side.lower()] = round(knee["smoothed"], 2) if usable else -1
            if usable:
                where = reading["points"][list(KNEES[side])] / reading["size"]
                packet[f"{side.lower()}_leg"] = [round(float(v), 5) for v in where.ravel()]
        try:
            self.socket.sendto(json.dumps(packet).encode(), self.address)
        except OSError:
            pass


class Tracker:
    """Knee and body measurements: everything here works without a camera, so it can be tested."""

    def __init__(self):
        self.knees = {side: Knee() for side in SIDES}
        self.check_leg = "Right"
        self.camera_angle = 90
        self.previous = None                # last frame's points, to keep the legs apart
        self.check = None                   # (leg, target, end time, samples)
        self.checks = {side: {} for side in SIDES}  # leg -> target -> (measured, spread)
        self.recorder = Recorder()
        self.frames = 0                     # never go back, unlike the numbers on the screen (key C)
        self.seen = {side: 0 for side in SIDES}

    @property
    def recording(self):
        return self.recorder.writer is not None

    def clear(self):
        for knee in self.knees.values():
            knee.clear()
        for checks in self.checks.values():
            checks.clear()

    def next_camera_angle(self):
        self.camera_angle = CAMERA_ANGLES[(CAMERA_ANGLES.index(self.camera_angle) + 1) % len(CAMERA_ANGLES)]
        for knee in self.knees.values():
            knee.restart()

    def update(self, now, points, scores, width, height):
        """Takes one frame's keypoints in pixels (or None). Returns everything to draw, or None if nobody is in view."""
        self.frames += 1
        for knee in self.knees.values():
            knee.frames += 1
        reading = None
        if points is None:
            self.previous = None
        else:
            points, scores = keep_legs_apart(points, scores, self.previous)
            self.previous = points
            # The body's side plane seen from an angle looks squeezed sideways: stretch it back.
            plane = points * (1.0 / math.sin(math.radians(self.camera_angle)), 1.0)
            reading = dict(points=points, scores=scores, size=(width, height), knees={}, joints={})
            for side, ids in KNEES.items():
                score = float(min(scores[i] for i in ids))
                raw = flexion(*plane[list(ids)])
                usable = score >= MIN_SCORE
                if usable:
                    self.seen[side] += 1
                    self.knees[side].add(now, raw)
                    if self.check and self.check[0] == side:
                        self.check[3].append(self.knees[side].smoothed)
                reading["knees"][side] = dict(raw=raw, smoothed=self.knees[side].smoothed, score=score, usable=usable)
            for name, (sides, zero_is_straight) in JOINTS.items():
                for side, ids in sides.items():
                    bend = flexion(*plane[list(ids)])
                    reading["joints"][name, side] = (bend if zero_is_straight else 180.0 - bend,
                                                     float(min(scores[i] for i in ids)))
            reading["lean"] = self._lean(plane)
            self._write(now, reading, width, height)
        self._finish_check(now)
        for knee in self.knees.values():
            knee.trim(now)
        return reading

    @staticmethod
    def _lean(plane):
        """Trunk tilt from straight up, degrees: the angle from mid-hip to mid-shoulder against vertical."""
        trunk = (plane[5] + plane[6]) / 2 - (plane[11] + plane[12]) / 2
        size = np.linalg.norm(trunk)
        return math.degrees(math.acos(float(np.clip(-trunk[1] / size, -1.0, 1.0)))) if size else 0.0

    def start_check(self, now, target):
        self.check = (self.check_leg, target, now + CHECK_SECONDS, [])

    def _finish_check(self, now):
        if self.check and now >= self.check[2]:
            leg, target, _, samples = self.check
            if len(samples) > 5:
                self.checks[leg][target] = (statistics.mean(samples), statistics.pstdev(samples))
            self.check = None

    def toggle_recording(self, prefix="body", path=None):
        header = ["time_s", "camera_angle", "check_leg", "check_target"]
        for side in SIDES:
            header += [f"{side.lower()}_knee_raw", f"{side.lower()}_knee_smoothed", f"{side.lower()}_knee_score"]
        header += [f"{side.lower()}_{name.lower()}_deg" for name in JOINTS for side in SIDES]
        header.append("trunk_lean_deg")
        for name in LANDMARKS:  # position in the image, 0..1
            header += [f"{name}_x", f"{name}_y", f"{name}_score"]
        self.recorder.toggle(prefix, header, path)

    def _write(self, now, reading, width, height):
        if not self.recording:
            return
        row = [f"{now:.3f}", self.camera_angle, self.check[0] if self.check else "", self.check[1] if self.check else ""]
        for side in SIDES:
            knee = reading["knees"][side]
            smoothed = "" if knee["smoothed"] is None else f"{knee['smoothed']:.2f}"
            row += [f"{knee['raw']:.2f}", smoothed, f"{knee['score']:.3f}"]
        row += [f"{reading['joints'][name, side][0]:.2f}" for name in JOINTS for side in SIDES]
        row.append(f"{reading['lean']:.2f}")
        for (x, y), score in zip(reading["points"], reading["scores"]):
            row += [f"{x / width:.4f}", f"{y / height:.4f}", f"{score:.3f}"]
        self.recorder.row(row)


class Hand:
    """One hand's filtered finger bends and openness."""

    def __init__(self):
        self.filters = {name: OneEuroFilter() for name in list(FINGERS) + ["open"]}
        self.last_time = None
        self.wrist = None
        self.reading = None

    def add(self, now, points, scores):
        dt = max(now - self.last_time, 1e-3) if self.last_time else 1.0 / 30.0
        if self.last_time and now - self.last_time > LOST_SECONDS:
            self.filters = {name: OneEuroFilter() for name in self.filters}
        self.last_time = now
        self.wrist = points[0]
        fingers = {}
        for name, (knuckle, middle, outer, tip) in FINGERS.items():
            # Thumb: its two outer joints; fingers: knuckle (from the wrist) plus both finger joints.
            joints = ([flexion(points[knuckle], points[middle], points[outer]),
                       flexion(points[middle], points[outer], points[tip])] if name == "Thumb" else
                      [flexion(points[0], points[knuckle], points[middle]),
                       flexion(points[knuckle], points[middle], points[outer]),
                       flexion(points[middle], points[outer], points[tip])])
            score = float(min(scores[i] for i in (knuckle, middle, outer, tip)))
            fingers[name] = dict(bend=self.filters[name](sum(joints), dt), joints=joints, score=score)
        palm = np.linalg.norm(points[9] - points[0])
        reach = np.mean([np.linalg.norm(points[FINGERS[f][3]] - points[0]) for f in ("Index", "Middle", "Ring", "Pinky")])
        ratio = reach / palm if palm else OPEN_RATIO
        openness = 100.0 * float(np.clip((ratio - FIST_RATIO) / (OPEN_RATIO - FIST_RATIO), 0.0, 1.0))
        self.reading = dict(points=points, scores=scores, fingers=fingers, open=self.filters["open"](openness, dt),
                            score=float(np.mean(scores)))
        return self.reading


class HandTracker:
    """Both hands. The picture is mirrored first, so the hand on the left of the screen is the patient's left."""

    def __init__(self):
        self.hands = {side: Hand() for side in SIDES}
        self.recorder = Recorder()

    @property
    def recording(self):
        return self.recorder.writer is not None

    def clear(self):
        self.hands = {side: Hand() for side in SIDES}

    def update(self, now, found, width, height):
        """found: list of (points, scores) per hand, in pixels of the mirrored picture. Returns {side: reading}."""
        found = [f for f in found if float(np.mean(f[1])) >= MIN_SCORE][:2]
        if len(found) == 2:
            found.sort(key=lambda f: f[0][0][0])
            sides = list(SIDES)
        elif len(found) == 1:
            sides = [self._side_of(found[0][0][0], width)]
        else:
            sides = []
        readings = {side: self.hands[side].add(now, points, scores) for side, (points, scores) in zip(sides, found)}
        self._write(now, readings, width, height)
        return readings

    def _side_of(self, wrist, width):
        """A lone hand keeps the side it had if it is still near there; otherwise its half of the screen decides."""
        near = [(np.linalg.norm(wrist - hand.wrist), side) for side, hand in self.hands.items() if hand.wrist is not None]
        if near:
            distance, side = min(near)
            if distance < width * 0.15:
                return side
        return "Left" if wrist[0] < width / 2 else "Right"

    def toggle_recording(self, prefix="hands", path=None):
        header = ["time_s"]
        for side in SIDES:
            s = side.lower()
            header += [f"{s}_seen", f"{s}_open_pct"] + [f"{s}_{f.lower()}_bend_deg" for f in FINGERS]
            header += [f"{s}_p{i}_{axis}" for i in range(21) for axis in ("x", "y", "score")]
        self.recorder.toggle(prefix, header, path)

    def _write(self, now, readings, width, height):
        if not self.recording:
            return
        row = [f"{now:.3f}"]
        for side in SIDES:
            hand = readings.get(side)
            if hand is None:
                row += ["0", ""] + [""] * len(FINGERS) + [""] * 63
                continue
            row += ["1", f"{hand['open']:.1f}"] + [f"{hand['fingers'][f]['bend']:.1f}" for f in FINGERS]
            for (x, y), score in zip(hand["points"], hand["scores"]):
                row += [f"{x / width:.4f}", f"{y / height:.4f}", f"{score:.3f}"]
        self.recorder.row(row)


def colour_for(score):
    return GREEN if score >= GOOD_SCORE else YELLOW if score >= MIN_SCORE else RED


def text(img, value, x, y, scale=0.55, colour=WHITE, thickness=1):
    cv2.putText(img, value, (x, y), cv2.FONT_HERSHEY_SIMPLEX, scale, colour, thickness, cv2.LINE_AA)


def place_video(canvas, frame):
    """Camera on the left of the canvas; returns how to map picture pixels onto the canvas."""
    area_w = CANVAS_W - PANEL_W
    scale = min(area_w / frame.shape[1], CANVAS_H / frame.shape[0])
    w, h = int(frame.shape[1] * scale), int(frame.shape[0] * scale)
    x0, y0 = (area_w - w) // 2, (CANVAS_H - h) // 2
    canvas[y0:y0 + h, x0:x0 + w] = cv2.resize(frame, (w, h))
    return lambda p: (int(p[0] * scale) + x0, int(p[1] * scale) + y0)


def draw_video(canvas, frame, reading, legs_only=False):
    """The skeleton on top of the camera, with the two legs in their own colours."""
    to_canvas = place_video(canvas, frame)
    if not reading:
        text(canvas, "No person in view", 24, 44, 0.9, RED, 2)
        return
    points = [to_canvas(p) for p in reading["points"]]
    scores = reading["scores"]
    for a, b in LEG_BONES if legs_only else BONES:
        if min(scores[a], scores[b]) >= MIN_SCORE:
            cv2.line(canvas, points[a], points[b], WHITE, 2, cv2.LINE_AA)
    if not legs_only:
        for p, score in zip(points, scores):
            if score >= MIN_SCORE:
                cv2.circle(canvas, p, 3, colour_for(score), -1, cv2.LINE_AA)
    for side, ids in KNEES.items():
        knee = reading["knees"][side]
        colour = SIDE_COLOURS[side] if knee["usable"] else RED
        cv2.line(canvas, points[ids[0]], points[ids[1]], colour, 5, cv2.LINE_AA)
        cv2.line(canvas, points[ids[1]], points[ids[2]], colour, 5, cv2.LINE_AA)
        for i in ids:
            cv2.circle(canvas, points[i], 8, WHITE, -1, cv2.LINE_AA)
            cv2.circle(canvas, points[i], 8, colour, 2, cv2.LINE_AA)
        other = KNEES["Right" if side == "Left" else "Left"][1]
        offset = 16 if points[ids[1]][0] >= points[other][0] else -92  # labels go outwards, so they never collide
        label = f"{side[0]} {knee['raw']:.0f}"
        text(canvas, label, points[ids[1]][0] + offset, points[ids[1]][1] - 12, 0.75, (0, 0, 0), 4)
        text(canvas, label, points[ids[1]][0] + offset, points[ids[1]][1] - 12, 0.75, colour, 2)


def draw_graph(canvas, tracker, now, x, y, w, h):
    cv2.rectangle(canvas, (x, y), (x + w, y + h), (55, 52, 50), -1)
    for degrees in (0, 45, 90, 135):
        gy = y + h - int(degrees / GRAPH_MAX * h)
        cv2.line(canvas, (x, gy), (x + w, gy), (85, 82, 80), 1)
        text(canvas, str(degrees), x + 4, gy - 3, 0.36, GREY)
    for side in SIDES:
        pts = [(x + w - int((now - item[0]) / GRAPH_SECONDS * w),
                y + h - int(min(max(item[2], 0.0), GRAPH_MAX) / GRAPH_MAX * h)) for item in tracker.knees[side].history]
        if len(pts) > 1:
            cv2.polylines(canvas, [np.array(pts, np.int32)], False, SIDE_COLOURS[side], 2, cv2.LINE_AA)


def draw_footer(canvas, speed, keys):
    x = CANVAS_W - PANEL_W + 20
    camera_fps, tracking_fps = speed
    text(canvas, f"Camera {camera_fps:.0f} fps    Tracking {tracking_fps:.0f} fps", x, 636, 0.5,
         GREEN if min(speed) >= 25 else YELLOW if min(speed) >= 15 else RED)
    text(canvas, keys[0], x, 664, 0.46, GREY)
    text(canvas, keys[1], x, 688, 0.46, GREY)


def draw_panel(canvas, tracker, reading, now, speed, knees_only=False, unity_port=None):
    x = CANVAS_W - PANEL_W + 20
    columns = {"Left": x + 120, "Right": x + 250}
    canvas[:, CANVAS_W - PANEL_W:] = DARK
    title = "Knees only" if knees_only else "Full body"
    text(canvas, f"{title}   camera {tracker.camera_angle}", x, 32, 0.65, WHITE, 2)
    if tracker.recording:
        cv2.circle(canvas, (CANVAS_W - 22, 27), 8, RED, -1, cv2.LINE_AA)

    # Both knees, side by side.
    bar_w = (PANEL_W - 60) // 2
    for i, side in enumerate(SIDES):
        kx = x + i * (bar_w + 20)
        knee = reading["knees"][side] if reading else None
        usable = knee and knee["usable"]
        text(canvas, side.upper(), kx, 60, 0.5, SIDE_COLOURS[side], 1)
        text(canvas, f"{knee['smoothed']:.0f}" if usable else "--", kx, 118, 2.0, WHITE if usable else GREY, 4)
        score = min(knee["score"], 1.0) if knee else 0.0
        cv2.rectangle(canvas, (kx, 130), (kx + bar_w, 136), (70, 68, 66), -1)
        cv2.rectangle(canvas, (kx, 130), (kx + int(bar_w * score), 136), colour_for(score), -1)

    draw_graph(canvas, tracker, now, x, 146, PANEL_W - 40, 104)

    # Quality of each knee's reading.
    def row(y, label, values, scale=0.46, colours=None):
        text(canvas, label, x, y, scale, GREY)
        for side in SIDES:
            text(canvas, values[side], columns[side], y, scale, colours[side] if colours else WHITE)

    def knee_range(k):
        return "--" if k.lowest is None else f"{k.lowest:.0f} - {k.highest:.0f}"

    def jitter(k):
        value = k.jitter(now)
        return "--" if value is None else f"{value:.1f}"

    def seen(k):
        return f"{100.0 * k.seen / k.frames:.0f}%" if k.frames else "--"

    knees = tracker.knees
    row(272, "Knee", {s: s for s in SIDES}, colours=SIDE_COLOURS)
    row(292, "Range", {s: knee_range(knees[s]) for s in SIDES})
    row(310, "Jitter (still)", {s: jitter(knees[s]) for s in SIDES})
    row(328, "Seen", {s: seen(knees[s]) for s in SIDES})
    row(346, "Jumps", {s: str(knees[s].jumps) for s in SIDES})

    if not knees_only:
        text(canvas, "Whole body", x, 378, 0.5, BLUE)
        y = 398
        for name in JOINTS:
            values, colours = {}, {}
            for side in SIDES:
                joint = reading["joints"][name, side] if reading else None
                values[side] = "--" if joint is None or joint[1] < MIN_SCORE else f"{joint[0]:.0f}"
                colours[side] = colour_for(joint[1]) if joint else GREY
            row(y, name, values, colours=colours)
            y += 18
        text(canvas, "Trunk lean", x, y, 0.46, GREY)
        text(canvas, f"{reading['lean']:.0f}" if reading else "--", columns["Left"], y, 0.46)

    # Check against a real angle.
    text(canvas, f"Check {tracker.check_leg.lower()} knee", x, 510, 0.5, BLUE)
    if tracker.check:
        left = max(0.0, tracker.check[2] - now)
        text(canvas, f"Hold still at {tracker.check[1]}...  {left:.1f}", x + 170, 510, 0.5, YELLOW)
    y = 532
    for target in (0, 45, 90):
        result = tracker.checks[tracker.check_leg].get(target)
        if result:
            error = result[0] - target
            colour = GREEN if abs(error) <= 5 else YELLOW if abs(error) <= 10 else RED
            text(canvas, f"{target:>2}:  read {result[0]:.1f}   error {error:+.1f}   spread {result[1]:.1f}", x, y, 0.47, colour)
        else:
            text(canvas, f"{target:>2}:  not checked", x, y, 0.47, GREY)
        y += 20

    if unity_port:
        text(canvas, f"Sending knee angles to Unity (port {unity_port})", x, 608, 0.45, BLUE)
    draw_footer(canvas, speed, ("Y camera angle   L check knee   0/4/9 check", "M menu  R record  N camera  C clear  Q quit"))


def render(frame, tracker, reading, now, speed, knees_only=False, unity_port=None):
    canvas = np.zeros((CANVAS_H, CANVAS_W, 3), np.uint8)
    draw_video(canvas, frame, reading, legs_only=knees_only)
    draw_panel(canvas, tracker, reading, now, speed, knees_only, unity_port)
    return canvas


def render_hands(frame, tracker, readings, speed):
    canvas = np.zeros((CANVAS_H, CANVAS_W, 3), np.uint8)
    to_canvas = place_video(canvas, frame)
    if not readings:
        text(canvas, "No hands in view", 24, 44, 0.9, RED, 2)
    for side, hand in readings.items():
        points = [to_canvas(p) for p in hand["points"]]
        for name, ids in FINGERS.items():
            chain = (0,) + ids
            for a, b in zip(chain, chain[1:]):
                cv2.line(canvas, points[a], points[b], FINGER_COLOURS[name], 3, cv2.LINE_AA)
        for p, score in zip(points, hand["scores"]):
            cv2.circle(canvas, p, 4, WHITE if score >= MIN_SCORE else RED, -1, cv2.LINE_AA)
        wrist = points[0]
        text(canvas, f"{side[0]} {hand['open']:.0f}% open", wrist[0] - 60, wrist[1] + 30, 0.7, (0, 0, 0), 4)
        text(canvas, f"{side[0]} {hand['open']:.0f}% open", wrist[0] - 60, wrist[1] + 30, 0.7, SIDE_COLOURS[side], 2)

    x = CANVAS_W - PANEL_W + 20
    canvas[:, CANVAS_W - PANEL_W:] = DARK
    text(canvas, "Hands & fingers", x, 32, 0.65, WHITE, 2)
    if tracker.recording:
        cv2.circle(canvas, (CANVAS_W - 22, 27), 8, RED, -1, cv2.LINE_AA)
    y = 70
    for side in SIDES:
        hand = readings.get(side)
        text(canvas, f"{side.upper()} HAND", x, y, 0.55, SIDE_COLOURS[side], 2)
        if hand is None:
            text(canvas, "not in view", x + 160, y, 0.5, GREY)
            y += 270
            continue
        text(canvas, f"{hand['open']:.0f}% open", x + 160, y + 2, 0.8, WHITE, 2)
        y += 22
        bar_x, bar_w = x + 80, PANEL_W - 170
        for name in FINGERS:
            finger = hand["fingers"][name]
            share = float(np.clip(finger["bend"] / FINGER_MAX_BEND[name], 0.0, 1.0))
            y += 34
            text(canvas, name, x, y, 0.5, FINGER_COLOURS[name])
            cv2.rectangle(canvas, (bar_x, y - 14), (bar_x + bar_w, y - 2), (70, 68, 66), -1)
            cv2.rectangle(canvas, (bar_x, y - 14), (bar_x + int(bar_w * share), y - 2), FINGER_COLOURS[name], -1)
            text(canvas, f"{finger['bend']:.0f}", bar_x + bar_w + 10, y, 0.5, colour_for(finger["score"]))
            joints = "  ".join(f"{j:.0f}" for j in finger["joints"])
            text(canvas, joints, bar_x, y + 14, 0.38, GREY)
        y += 60
    text(canvas, "Bend = all of a finger's joints added up, degrees", x, 600, 0.42, GREY)
    draw_footer(canvas, speed, ("Hands 40-80 cm from the camera", "M menu  R record  N camera  C clear  Q quit"))
    return canvas


def render_menu(hover):
    canvas = np.full((CANVAS_H, CANVAS_W, 3), DARK, np.uint8)
    text(canvas, "Knee Tracker", 60, 90, 1.6, WHITE, 3)
    text(canvas, "Choose what to track: click a card or press its number", 60, 135, 0.7, GREY, 1)
    cards = [("1", "Knees only", ["Both knee angles", "Accuracy checks at 0 / 45 / 90", "Camera at the side, 2-3 m"]),
             ("2", "Full body", ["Knees, hips, ankles, elbows,", "shoulders and trunk lean", "Camera at the side, 2-3 m"]),
             ("3", "Hands & fingers", ["Every finger's bend", "How open each hand is", "Hands 40-80 cm from camera"])]
    for i, (number, title, lines) in enumerate(cards):
        x0, y0, w, h = 60 + i * 400, 190, 360, 380
        selected = hover == i
        cv2.rectangle(canvas, (x0, y0), (x0 + w, y0 + h), (70, 66, 62) if selected else (48, 46, 44), -1)
        cv2.rectangle(canvas, (x0, y0), (x0 + w, y0 + h), BLUE if selected else (80, 78, 76), 2)
        text(canvas, number, x0 + 30, y0 + 110, 3.0, BLUE, 6)
        text(canvas, title, x0 + 30, y0 + 180, 1.0, WHITE, 2)
        for j, line in enumerate(lines):
            text(canvas, line, x0 + 30, y0 + 230 + j * 34, 0.6, GREY)
    text(canvas, "Q quits.   M in any mode comes back here.", 60, 640, 0.6, GREY)
    return canvas


def choose_mode():
    """Shows the menu until a mode is picked; returns its key, or None to quit."""
    state = {"hover": None, "picked": None}

    def on_mouse(event, x, y, flags, param):
        card = (x - 60) // 400 if 190 <= y <= 570 and (x - 60) % 400 <= 360 and 60 <= x <= 1220 else None
        state["hover"] = card
        if event == cv2.EVENT_LBUTTONUP and card is not None:
            state["picked"] = card

    cv2.setMouseCallback(WINDOW, on_mouse)
    while state["picked"] is None:
        cv2.imshow(WINDOW, render_menu(state["hover"]))
        key = cv2.waitKey(30) & 0xFF
        if key in (ord("q"), ord("Q"), 27) or cv2.getWindowProperty(WINDOW, cv2.WND_PROP_VISIBLE) < 1:
            return None
        if key in (ord("1"), ord("2"), ord("3")):
            state["picked"] = key - ord("1")
    cv2.setMouseCallback(WINDOW, lambda *a: None)
    return list(APP_MODES)[state["picked"]]


def open_camera(args, start=0):
    """Returns (capture, index). Black cameras are skipped: Meta Quest Link adds virtual ones that show nothing.
    MSMF goes first: through DirectShow the webcam fell back to raw YUY2 at 10 fps, through MSMF it gives 30 fps."""
    if args.video:
        capture = cv2.VideoCapture(args.video)
        return (capture, 0) if capture.isOpened() else (None, 0)
    indexes = [args.camera] if args.camera is not None else [(start + i) % MAX_CAMERAS for i in range(MAX_CAMERAS)]
    for backend in (cv2.CAP_MSMF, cv2.CAP_DSHOW):
        for index in indexes:
            capture = cv2.VideoCapture(index, backend)
            if capture.isOpened():
                capture.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))
                capture.set(cv2.CAP_PROP_FRAME_WIDTH, 1280)
                capture.set(cv2.CAP_PROP_FRAME_HEIGHT, 720)
                ok, frame = capture.read()
                if ok and (args.camera is not None or frame.mean() > 3):
                    print(f"Using camera {index} through {capture.getBackendName()}")
                    return capture, index
            capture.release()
    return None, 0


class CameraReader:
    """Reads the camera on its own thread, so waiting for frames and tracking happen at the same time.
    Only the newest frame is kept: late is worse than skipped."""

    def __init__(self, capture):
        self.capture = capture
        self.frame = None
        self.fresh = threading.Condition()
        self.frame_time = 1.0 / 30.0
        self.running = True
        self.thread = threading.Thread(target=self._read, daemon=True)
        self.thread.start()

    def _read(self):
        last = time.perf_counter()
        while self.running:
            ok, frame = self.capture.read()
            now = time.perf_counter()
            self.frame_time += (now - last - self.frame_time) * 0.05
            last = now
            with self.fresh:
                self.frame = frame if ok else None
                self.running = self.running and ok
                self.fresh.notify_all()

    def next(self):
        """Waits for a frame that hasn't been handed out yet; None when the camera has stopped."""
        with self.fresh:
            while self.frame is None and self.running:
                self.fresh.wait(1.0)
            frame, self.frame = self.frame, None
            return frame

    def stop(self):
        self.running = False
        self.thread.join(timeout=2.0)
        self.capture.release()


class PoseModel:
    """RTMPose on the person's box. Each frame's pose gives the next frame's box, so the person search only runs
    when nobody is being followed, and never stalls a tracked session."""

    def __init__(self):
        from rtmlib import RTMPose, YOLOX

        self.find = YOLOX(model_path("body_find"), model_input_size=MODELS["body_find"][2], backend="onnxruntime", device="cpu")
        self.pose = RTMPose(model_path("body_pose"), model_input_size=MODELS["body_pose"][2], to_openpose=False,
                            backend="onnxruntime", device="cpu")
        self.box = None

    def __call__(self, frame):
        """Returns (points, scores) of the followed person, or (None, None)."""
        from rtmlib.tools.solution.pose_tracker import pose_to_bbox

        box = self.box
        if box is None:
            boxes = self.find(frame)
            if len(boxes) == 0:
                return None, None
            box = max(boxes, key=lambda b: (b[2] - b[0]) * (b[3] - b[1]))
        keypoints, scores = self.pose(frame, bboxes=[box])
        points, scores = np.asarray(keypoints[0], float), np.asarray(scores[0], float)
        if scores.mean() < MIN_SCORE:
            self.box = None
            return None, None
        self.box = pose_to_bbox(points)
        return points, scores


class HandModel:
    """Finds the hands each frame (the hand finder is fast) and measures up to two of them."""

    def __init__(self):
        from rtmlib import RTMDet, RTMPose

        self.find = RTMDet(model_path("hand_find"), model_input_size=MODELS["hand_find"][2], backend="onnxruntime", device="cpu")
        self.pose = RTMPose(model_path("hand_pose"), model_input_size=MODELS["hand_pose"][2], to_openpose=False,
                            backend="onnxruntime", device="cpu")

    def __call__(self, frame):
        """Returns a list of (points, scores), one per hand, biggest hands first."""
        boxes = sorted(self.find(frame), key=lambda b: (b[2] - b[0]) * (b[3] - b[1]), reverse=True)[:2]
        if not boxes:
            return []
        keypoints, scores = self.pose(frame, bboxes=boxes)
        return [(np.asarray(k, float), np.asarray(s, float)) for k, s in zip(keypoints, scores)]


def run_mode(app_mode, source, args, models):
    """Runs one mode until the user goes back to the menu ("menu") or quits ("quit")."""
    hands = app_mode == "hands"
    if app_mode not in models:
        print(f"Loading the {APP_MODES[app_mode].lower()} model...")
        models[app_mode] = HandModel() if hands else PoseModel()
    model = models[app_mode]
    tracker = HandTracker() if hands else Tracker()
    unity = None
    if not hands:
        tracker.camera_angle = args.camera_angle
        unity = None if args.no_unity else UnitySender(args.unity_port, video=bool(args.video))
    prefix = {"knee": "knees", "body": "body", "hands": "hands"}[app_mode]
    if args.record:
        tracker.toggle_recording(prefix, args.record)
    frame_time, last_time, frame_number = 1.0 / 30.0, time.perf_counter(), 0
    result = "quit"
    while True:
        frame = source["capture"].read()[1] if args.video else source["reader"].next()
        if frame is None:
            if not args.video:
                print("The camera stopped sending frames")
            break
        frame = frame[:, :, :3]  # image sequences can carry an alpha channel
        if hands:
            frame = cv2.flip(frame, 1)  # a mirror: the patient's left hand shows on the left
        clock = time.perf_counter()
        frame_time += (clock - last_time - frame_time) * 0.05
        last_time = clock
        now = frame_number / 30.0 if args.video else clock  # a file plays at its own pace, not real time
        frame_number += 1
        if hands:
            reading = tracker.update(now, model(frame), frame.shape[1], frame.shape[0])
        else:
            reading = tracker.update(now, *model(frame), frame.shape[1], frame.shape[0])
            if unity:
                unity.send(reading, tracker)
        if args.no_window:
            continue
        reader = source["reader"]
        speed = (1.0 / (reader.frame_time if reader else frame_time), 1.0 / frame_time)
        canvas = (render_hands(frame, tracker, reading, speed) if hands else
                  render(frame, tracker, reading, now, speed, knees_only=app_mode == "knee",
                         unity_port=unity.address[1] if unity else None))
        cv2.imshow(WINDOW, canvas)

        key = cv2.waitKey(1) & 0xFF
        if key in (ord("q"), ord("Q"), 27) or cv2.getWindowProperty(WINDOW, cv2.WND_PROP_VISIBLE) < 1:
            break
        if key in (ord("m"), ord("M")):
            result = "menu"
            break
        if key in (ord("r"), ord("R")):
            tracker.toggle_recording(prefix)
        elif key in (ord("c"), ord("C")):
            tracker.clear()
        elif key in (ord("n"), ord("N")) and not args.video:
            reader.stop()
            args.camera = None
            capture, source["index"] = open_camera(args, source["index"] + 1)
            if capture is None:
                print("No other camera found")
                source["reader"] = None
                break
            source["reader"] = CameraReader(capture)
        elif not hands and key in (ord("l"), ord("L")):
            tracker.check_leg = "Left" if tracker.check_leg == "Right" else "Right"
        elif not hands and key in (ord("y"), ord("Y")):
            tracker.next_camera_angle()
        elif not hands and key in (ord("0"), ord("4"), ord("9")):
            tracker.start_check(now, {ord("0"): 0, ord("4"): 45, ord("9"): 90}[key])
    if tracker.recording:
        tracker.toggle_recording(prefix)
    return result


def run(args):
    capture, index = open_camera(args)
    if capture is None:
        print("\nNo camera found. Check that the webcam is plugged in, that no other app is using it,")
        print("and that Windows allows desktop apps to use the camera (Settings > Privacy > Camera).")
        if FROZEN:
            input("Press Enter to close.")
        return
    source = {"capture": capture, "index": index, "reader": None if args.video else CameraReader(capture)}
    if not args.no_window:
        cv2.namedWindow(WINDOW, cv2.WINDOW_NORMAL)
        cv2.resizeWindow(WINDOW, CANVAS_W, CANVAS_H)
    models = {}
    app_mode = args.app_mode
    while True:
        if app_mode is None:
            app_mode = choose_mode()
            if app_mode is None:
                break
        if run_mode(app_mode, source, args, models) != "menu" or source["reader"] is None and not args.video:
            break
        app_mode = None
    if source["reader"]:
        source["reader"].stop()
    else:
        capture.release()
    cv2.destroyAllWindows()


def self_test(path):
    """Runs the measuring and drawing code on made-up bodies and hands, without a camera, and saves the screens."""
    def body(left, right, wobble=0.0, hide_left=False, squeeze=1.0):
        """A figure on a 1280 x 720 frame, side on; the knee angles are in degrees."""
        points = np.tile((640.0, 90.0), (26, 1))
        scores = np.full(26, 0.9)
        for i, (angle, dx) in enumerate(((left, -35.0), (right, 35.0))):
            r = math.radians(angle + wobble)
            x = 640.0 + dx
            shin = (180.0 * math.sin(r), 180.0 * math.cos(r))
            for number, position in ((5, (x, 160)), (7, (x + 45, 240)), (9, (x + 90, 300)), (11, (x, 345)), (13, (x, 490)),
                                     (15, (x + shin[0], 490 + shin[1])), (20, (x + shin[0] + 35, 505 + shin[1])),
                                     (22, (x + shin[0] + 30, 505 + shin[1])), (24, (x + shin[0] - 10, 498 + shin[1]))):
                points[number + i] = position
            if hide_left and i == 0:
                scores[[13, 15, 20, 22, 24]] = 0.1
        points[:, 0] = 640.0 + (points[:, 0] - 640.0) * squeeze
        return points, scores

    for degrees in (0, 30, 45, 90, 120):
        points, _ = body(degrees, 10)
        assert abs(flexion(*points[list(KNEES["Left"])]) - degrees) < 0.5, degrees
        points, _ = body(10, degrees)
        assert abs(flexion(*points[list(KNEES["Right"])]) - degrees) < 0.5, degrees

    recording = os.path.join(HERE, "selftest.csv")
    tracker = Tracker()
    tracker.toggle_recording("body", recording)
    now, reading = 0.0, None
    frame = np.full((720, 1280, 3), 70, np.uint8)
    for i in range(300):
        now = i / 30
        if i == 157:  # the sweep passes through 45 here, so the leg stops without a jump
            tracker.start_check(now, 45)
        right = 45 if i >= 157 else 45 - 45 * math.cos(i / 30 * 1.5)
        points, scores = body(20, right, math.sin(i * 1.7) * 0.8)
        reading = tracker.update(now, points, scores, 1280, 720)
    tracker.toggle_recording()

    assert tracker.knees["Right"].jumps == 0 and tracker.knees["Left"].jumps == 0
    assert abs(tracker.checks["Right"][45][0] - 45) < 1.0, tracker.checks
    assert abs(reading["knees"]["Left"]["smoothed"] - 20) < 1.5, reading["knees"]
    assert abs(reading["knees"]["Right"]["smoothed"] - 45) < 1.5, reading["knees"]
    assert reading["lean"] < 1.0, reading["lean"]
    with open(recording, newline="") as f:
        rows = list(csv.reader(f))
    assert len(rows) == 301 and len(rows[0]) == len(rows[1]) == 4 + 6 + 8 + 1 + 26 * 3, (len(rows), len(rows[0]))
    os.remove(recording)
    base = os.path.splitext(path)[0]
    cv2.imwrite(path, render(frame, tracker, reading, now, (30.0, 30.0)))
    cv2.imwrite(base + "_knees.png", render(frame, tracker, reading, now, (30.0, 30.0), knees_only=True, unity_port=UNITY_PORT))

    # The packet Unity gets: the filtered angles, -1 for a leg the camera can't use.
    listener = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    listener.bind(("127.0.0.1", 0))
    listener.settimeout(2.0)
    UnitySender(listener.getsockname()[1]).send(reading)
    packet = json.loads(listener.recv(1024))
    assert abs(packet["right"] - 45) < 1.5 and abs(packet["left"] - 20) < 1.5, packet
    for side, ids in KNEES.items():  # hip, knee, ankle as fractions of the picture
        expected = (reading["points"][list(ids)] / (1280, 720)).ravel()
        assert np.allclose(packet[f"{side.lower()}_leg"], expected, atol=1e-4), packet
    hidden = tracker.update(now + 0.01, *body(20, 45, hide_left=True), 1280, 720)
    UnitySender(listener.getsockname()[1]).send(hidden, tracker)
    packet = json.loads(listener.recv(1024))
    assert packet["left"] == -1 and packet["right"] > 0, packet
    assert packet["camera_angle"] == 90 and packet["tracker"] == TRACKER_NAME, packet
    assert (packet["frames"], packet["left_seen"], packet["right_seen"]) == (301, 300, 301), packet
    assert "left_leg" not in packet and len(packet["right_leg"]) == 6, packet
    UnitySender(listener.getsockname()[1]).send(None)
    assert json.loads(listener.recv(1024)) == {"left": -1, "right": -1}
    listener.close()
    cv2.imwrite(base + "_menu.png", render_menu(1))

    # One frame with the legs swapped doesn't reach the reading.
    points, scores = body(20, 45)
    left, right = list(LEG_POINTS["Left"]), list(LEG_POINTS["Right"])
    points[left + right] = points[right + left]
    swapped = tracker.update(now + 0.03, points, scores, 1280, 720)
    assert abs(swapped["knees"]["Right"]["raw"] - 45) < 3 and abs(swapped["knees"]["Left"]["raw"] - 20) < 3, swapped["knees"]
    # A hidden leg stops counting; the other one carries on.
    hidden = tracker.update(now + 0.06, *body(20, 45, hide_left=True), 1280, 720)
    assert not hidden["knees"]["Left"]["usable"] and hidden["knees"]["Right"]["usable"]
    # A side plane seen from 45 degrees is squeezed sideways; telling the app the angle undoes it.
    tracker = Tracker()
    tracker.camera_angle = 45
    squeezed = tracker.update(0.0, *body(20, 60, squeeze=math.sin(math.radians(45))), 1280, 720)
    assert abs(squeezed["knees"]["Right"]["raw"] - 60) < 0.5, squeezed["knees"]
    assert tracker.update(now, None, None, 1280, 720) is None

    # Hands: a flat hand with each finger curled by a known amount at every joint.
    def hand(cx, curls):
        """Palm up the screen, fingers pointing up; curls: degrees per joint for thumb, index ... pinky."""
        points = np.zeros((21, 2))
        points[0] = (cx, 560)
        spread = {"Thumb": -50, "Index": -12, "Middle": 0, "Ring": 12, "Pinky": 24}
        for (name, ids), curl in zip(FINGERS.items(), curls):
            heading = math.radians(spread[name])
            x, y = cx + 120 * math.sin(heading) * (0.6 if name == "Thumb" else 1), 560 - 120 * math.cos(heading) * (0.5 if name == "Thumb" else 1)
            points[ids[0]] = (x, y)
            for joint, length in zip(ids[1:], (45, 32, 26)):
                heading += math.radians(curl)
                x, y = x + length * math.sin(heading), y - length * math.cos(heading)
                points[joint] = (x, y)
        return points, np.full(21, 0.9)

    hands = HandTracker()
    open_left = hand(330, [0, 0, 0, 0, 0])
    curled_right = hand(900, [30, 40, 40, 40, 40])
    readings = {}
    for i in range(30):
        readings = hands.update(i / 30, [curled_right, open_left], 1280, 720)
    assert set(readings) == {"Left", "Right"}, readings.keys()
    assert readings["Left"]["open"] > readings["Right"]["open"] + 20, (readings["Left"]["open"], readings["Right"]["open"])
    middle = readings["Right"]["fingers"]["Middle"]
    assert abs(middle["joints"][1] - 40) < 1 and abs(middle["joints"][2] - 40) < 1, middle["joints"]
    assert readings["Left"]["fingers"]["Index"]["bend"] < 15, readings["Left"]["fingers"]["Index"]
    lone = hands.update(1.1, [open_left], 1280, 720)
    assert list(lone) == ["Left"], lone.keys()
    hands.toggle_recording("hands", recording)
    hands.update(1.2, [open_left, curled_right], 1280, 720)
    hands.update(1.25, [], 1280, 720)
    hands.toggle_recording()
    with open(recording, newline="") as f:
        rows = list(csv.reader(f))
    assert len(rows) == 3 and len(rows[0]) == len(rows[1]) == len(rows[2]) == 1 + 2 * (2 + 5 + 63), (len(rows), len(rows[0]))
    os.remove(recording)
    cv2.imwrite(base + "_hands.png", render_hands(frame, hands, readings, (30.0, 30.0)))
    folder = os.path.join(HERE, "Recordings")
    if os.path.isdir(folder) and not os.listdir(folder):
        os.rmdir(folder)
    print("Self-test passed:", path)


def main():
    parser = argparse.ArgumentParser(description="Check knee, body and hand tracking from a webcam")
    parser.add_argument("--app-mode", choices=list(APP_MODES), help="skip the menu and start in this mode")
    parser.add_argument("--camera", type=int, help="webcam number; by default the first one that works")
    parser.add_argument("--video", help="use a video file (or image sequence like dir/%%04d.png) instead of a camera")
    parser.add_argument("--camera-angle", type=int, default=90, choices=CAMERA_ANGLES, help="degrees from the patient's front")
    parser.add_argument("--record", metavar="CSV", help="record from the start to this file")
    parser.add_argument("--unity-port", type=int, default=UNITY_PORT, help="where the Unity games listen for knee angles")
    parser.add_argument("--no-unity", action="store_true", help="don't send knee angles to Unity")
    parser.add_argument("--no-window", action="store_true", help="no screen, for processing a file (needs --app-mode)")
    parser.add_argument("--selftest", metavar="PNG", help="test without a camera and save the screens")
    args = parser.parse_args()
    if args.no_window and not args.app_mode:
        parser.error("--no-window needs --app-mode")
    if args.selftest:
        self_test(args.selftest)
    else:
        run(args)


if __name__ == "__main__":
    main()
