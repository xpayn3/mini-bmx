"""Video -> rider skeleton for reference (MediaPipe Pose, Apache 2.0).

Reads a stretch of a video, finds the rider's body in every frame and writes:
  <out>/joints.csv   every frame: the 33 MediaPipe points (image px + visibility, rough 3D metres about the hips)
  <out>/angles.csv   every frame: body angles measured in the picture (reliable for side views)
  <out>/sheet.png    contact sheet: frames with the skeleton drawn on and the angles printed
  <out>/overlay.mp4  (with --overlay) the stretch with the skeleton drawn on

Angles (degrees, in the picture plane; the camera is taken as level):
  torso   hips -> shoulders from upright, + = leaning the way he faces
  hip     shoulder-hip-knee (180 = straight)
  knee    hip-knee-ankle (180 = straight)
  elbow   shoulder-elbow-wrist (180 = straight)
  ext     hip-to-ankle distance / (thigh + shin): 1 = legs straight, lower = crouched
  head    ear -> nose line vs horizontal, + = looking down
  bar     feet -> hands line from upright, + = hands ahead of the feet (follows the bike's pitch:
          the hands are on the grips and the feet on the pedals; compare it, not its absolute value)
An image (a contact sheet) works too: --grid cols,rows cuts it into tiles, each tracked as a still.
The side nearer the camera (the more visible) is used for the limbs.

Setup (once): a venv with mediapipe + opencv-python + numpy, and pose_landmarker_heavy.task from
https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_heavy/float16/latest/pose_landmarker_heavy.task

Example:
  python tools/video_pose.py clip.mp4 --start 832 --end 845 --out out/jump --crop 300,100,1300,900 --overlay
"""
import argparse, csv, math, os, sys
import cv2
import numpy as np
import mediapipe as mp
from mediapipe.tasks.python import vision, BaseOptions

NAMES = ["nose", "l_eye_in", "l_eye", "l_eye_out", "r_eye_in", "r_eye", "r_eye_out", "l_ear", "r_ear",
         "mouth_l", "mouth_r", "l_shoulder", "r_shoulder", "l_elbow", "r_elbow", "l_wrist", "r_wrist",
         "l_pinky", "r_pinky", "l_index", "r_index", "l_thumb", "r_thumb", "l_hip", "r_hip", "l_knee", "r_knee",
         "l_ankle", "r_ankle", "l_heel", "r_heel", "l_foot", "r_foot"]
IX = {n: i for i, n in enumerate(NAMES)}
BONES = [(11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (11, 23), (12, 24), (23, 24), (23, 25), (25, 27),
         (24, 26), (26, 28), (27, 29), (29, 31), (27, 31), (28, 30), (30, 32), (28, 32), (0, 7), (0, 8)]


def ang3(a, b, c):
    v1, v2 = a - b, c - b
    n = np.linalg.norm(v1) * np.linalg.norm(v2)
    if n < 1e-6:
        return float("nan")
    return math.degrees(math.acos(max(-1.0, min(1.0, float(np.dot(v1, v2) / n)))))


def angles(P, vis):
    """P: 33 x 2 image px (y down). Returns dict of picture-plane angles."""
    side = "l" if vis[IX["l_hip"]] + vis[IX["l_knee"]] + vis[IX["l_shoulder"]] >= \
        vis[IX["r_hip"]] + vis[IX["r_knee"]] + vis[IX["r_shoulder"]] else "r"
    g = lambda n: P[IX[f"{side}_{n}"]]
    sh = (P[11] + P[12]) / 2
    hp = (P[23] + P[24]) / 2
    # which way he faces in the picture: nose ahead of the ears
    ears = (P[7] + P[8]) / 2
    face = 1.0 if P[0][0] >= ears[0] else -1.0
    t = sh - hp
    torso = math.degrees(math.atan2(t[0] * face, -t[1]))   # 0 = upright, + = leaning forward
    thigh = np.linalg.norm(g("knee") - g("hip"))
    shin = np.linalg.norm(g("ankle") - g("knee"))
    ext = np.linalg.norm(g("ankle") - g("hip")) / max(thigh + shin, 1e-6)
    hf = g("wrist") - (g("ankle") + g("foot")) / 2      # grips -> pedals: follows the bike's pitch
    bar = math.degrees(math.atan2(hf[0] * face, -hf[1]))
    e = P[0] - P[IX[f"{side}_ear"]]
    head = math.degrees(math.atan2(e[1], abs(e[0]) + 1e-6))
    return {
        "side": side, "face": int(face),
        "torso": torso,
        "hip": ang3(g("shoulder"), g("hip"), g("knee")),
        "knee": ang3(g("hip"), g("knee"), g("ankle")),
        "elbow": ang3(g("shoulder"), g("elbow"), g("wrist")),
        "ext": ext, "head": head, "bar": bar,
        "vis": float(np.mean(vis[[11, 12, 23, 24, 25, 26, 27, 28]])),
    }


def draw(img, P, vis, a, label):
    for i, j in BONES:
        if min(vis[i], vis[j]) > 0.3:
            cv2.line(img, tuple(int(v) for v in P[i]), tuple(int(v) for v in P[j]), (0, 255, 255), 3, cv2.LINE_AA)
    for i in range(11, 33):
        if vis[i] > 0.3:
            cv2.circle(img, tuple(int(v) for v in P[i]), 5, (0, 80, 255), -1, cv2.LINE_AA)
    lines = [label]
    if a:
        lines.append(f"torso {a['torso']:+.0f}  hip {a['hip']:.0f}  knee {a['knee']:.0f}")
        lines.append(f"elbow {a['elbow']:.0f}  ext {a['ext']:.2f}  bar {a['bar']:+.0f}  vis {a['vis']:.2f}")
    k = img.shape[0] / 420.0          # readable on the contact sheet's 360 px tiles
    y = int(34 * k)
    for s in lines:
        cv2.putText(img, s, (int(12 * k), y), cv2.FONT_HERSHEY_SIMPLEX, 0.9 * k, (0, 0, 0), int(5 * k), cv2.LINE_AA)
        cv2.putText(img, s, (int(12 * k), y), cv2.FONT_HERSHEY_SIMPLEX, 0.9 * k, (255, 255, 255), max(1, int(2 * k)), cv2.LINE_AA)
        y += int(34 * k)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("video")
    ap.add_argument("--start", type=float, default=0.0, help="seconds")
    ap.add_argument("--end", type=float, default=None, help="seconds")
    ap.add_argument("--out", default="pose_out")
    ap.add_argument("--crop", default="", help="x,y,w,h in source px (helps a small rider)")
    ap.add_argument("--model", default=os.path.join(os.environ.get("LOCALAPPDATA", ""), "RunoutTools", "models",
                                                     "pose_landmarker_heavy.task"))
    ap.add_argument("--sheet", type=int, default=16, help="frames on the contact sheet")
    ap.add_argument("--cut", type=float, default=28.0, help="frame change (0..255) that counts as a camera cut")
    ap.add_argument("--grid", default="", help="cols,rows: the input is an image of tiles (a contact sheet)")
    ap.add_argument("--upscale", type=float, default=1.0, help="scale each frame / tile before tracking")
    ap.add_argument("--overlay", action="store_true", help="also write overlay.mp4")
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)

    tiles = None
    if a.grid:
        src = cv2.imread(a.video)
        if src is None:
            sys.exit(f"can't read image {a.video}")
        c, r = (int(v) for v in a.grid.split(","))
        th, tw = src.shape[0] // r, src.shape[1] // c
        tiles = [src[j * th:(j + 1) * th, i * tw:(i + 1) * tw] for j in range(r) for i in range(c)]
        fps = 1.0
        cap = None
    else:
        cap = cv2.VideoCapture(a.video)
        if not cap.isOpened():
            sys.exit(f"can't open {a.video}")
        fps = cap.get(cv2.CAP_PROP_FPS) or 30.0
        cap.set(cv2.CAP_PROP_POS_MSEC, a.start * 1000.0)
    crop = [int(v) for v in a.crop.split(",")] if a.crop else None

    opts = vision.PoseLandmarkerOptions(base_options=BaseOptions(model_asset_path=a.model),
                                        running_mode=vision.RunningMode.IMAGE if tiles else vision.RunningMode.VIDEO,
                                        num_poses=1,
                                        min_pose_detection_confidence=0.3, min_tracking_confidence=0.3)
    lm = vision.PoseLandmarker.create_from_options(opts)

    frames, rows, arows, shots, bodies = [], [], [], [], []
    writer = None
    n = 0
    shot = 0
    prev = None
    while True:
        if tiles is not None:
            if n >= len(tiles):
                break
            img, t = tiles[n].copy(), float(n)
        else:
            ok, img = cap.read()
            if not ok:
                break
            t = cap.get(cv2.CAP_PROP_POS_MSEC) / 1000.0
        if a.end is not None and t > a.end:
            break
        if crop:
            x, y, w, h = crop
            img = img[y:y + h, x:x + w]
        if a.upscale != 1.0:
            img = cv2.resize(img, None, fx=a.upscale, fy=a.upscale, interpolation=cv2.INTER_CUBIC)
        H, W = img.shape[:2]
        # a camera cut: start tracking afresh (carrying the last pose across a cut locks onto rubbish)
        thumb = cv2.resize(cv2.cvtColor(img, cv2.COLOR_BGR2GRAY), (64, 36)).astype(np.float32)
        if tiles is None and prev is not None and float(np.mean(np.abs(thumb - prev))) > a.cut:
            shot += 1
            lm.close()
            lm = vision.PoseLandmarker.create_from_options(opts)
        prev = thumb
        rgb = cv2.cvtColor(img, cv2.COLOR_BGR2RGB)
        mi = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)
        res = lm.detect(mi) if tiles is not None else lm.detect_for_video(mi, int(t * 1000))
        ang = None
        if res.pose_landmarks:
            L = res.pose_landmarks[0]
            Wd = res.pose_world_landmarks[0]
            P = np.array([[p.x * W, p.y * H] for p in L])
            vis = np.array([p.visibility for p in L])
            ang = angles(P, vis)
            shots.append(shot)
            bodies.append([np.linalg.norm((P[11] + P[12]) / 2 - (P[23] + P[24]) / 2),
                           np.linalg.norm(P[23] - P[25]) + np.linalg.norm(P[25] - P[27]),
                           np.linalg.norm(P[24] - P[26]) + np.linalg.norm(P[26] - P[28])])
            row = [n, f"{t:.4f}"]
            for i, p in enumerate(L):
                row += [f"{P[i][0]:.1f}", f"{P[i][1]:.1f}", f"{vis[i]:.3f}",
                        f"{Wd[i].x:.4f}", f"{Wd[i].y:.4f}", f"{Wd[i].z:.4f}"]
            rows.append(row)
            arows.append([n, f"{t:.4f}", shot, ang["side"], ang["face"]] +
                         [f"{ang[k]:.2f}" for k in ("torso", "hip", "knee", "elbow", "ext", "head", "bar", "vis")])
            draw(img, P, vis, ang, f"#{n}  t={t:.2f}s")
        else:
            draw(img, np.zeros((33, 2)), np.zeros(33), None, f"#{n}  t={t:.2f}s  (no body found)")
        frames.append(img)
        if a.overlay:
            if writer is None:
                writer = cv2.VideoWriter(os.path.join(a.out, "overlay.mp4"), cv2.VideoWriter_fourcc(*"mp4v"),
                                         fps, (W, H))
            writer.write(img)
        n += 1
    if writer:
        writer.release()

    with open(os.path.join(a.out, "joints.csv"), "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["frame", "t"] + [f"{nm}_{c}" for nm in NAMES for c in ("px", "py", "vis", "wx", "wy", "wz")])
        w.writerows(rows)
    # suspect frames: torso or leg length (px) far off the median of the same shot = a bad lock
    ok = []
    B = np.array(bodies) if bodies else np.zeros((0, 3))
    S = np.array(shots)
    for i in range(len(arows)):
        m = np.median(B[S == S[i]], axis=0)
        r = B[i] / np.maximum(m, 1e-6)
        ok.append(int(0.7 < r[0] < 1.35 and 0.6 < max(r[1], r[2]) < 1.4))
    for r, o in zip(arows, ok):
        r.append(o)
    with open(os.path.join(a.out, "angles.csv"), "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["frame", "t", "shot", "side", "face", "torso", "hip", "knee", "elbow", "ext", "head", "bar", "vis", "ok"])
        w.writerows(arows)

    if frames:
        k = min(a.sheet, len(frames))
        pick = [frames[int(i * (len(frames) - 1) / max(k - 1, 1))] for i in range(k)]
        cols = 4
        th = 360
        tw = int(pick[0].shape[1] * th / pick[0].shape[0])
        tiles = [cv2.resize(p, (tw, th)) for p in pick]
        while len(tiles) % cols:
            tiles.append(np.zeros_like(tiles[0]))
        sheet = np.vstack([np.hstack(tiles[r * cols:(r + 1) * cols]) for r in range(len(tiles) // cols)])
        cv2.imwrite(os.path.join(a.out, "sheet.png"), sheet)

    found = len(rows)
    print(f"VIDEOPOSE frames={n} found={found} ({100.0 * found / max(n, 1):.0f}%) suspect={found - sum(ok)}"
          f" shots={shot + 1} fps={fps:.2f} out={a.out}")
    good = [r for r in arows if r[-1]]
    if good:
        A = np.array([[float(r[i]) for i in range(5, 13)] for r in good])
        for j, k in enumerate(("torso", "hip", "knee", "elbow", "ext", "head", "bar", "vis")):
            col = A[:, j][~np.isnan(A[:, j])]
            if len(col):
                print(f"  {k:6s} min {col.min():7.2f}  median {np.median(col):7.2f}  max {col.max():7.2f}")


if __name__ == "__main__":
    main()
