"""Rock scans for Unity (Poly Haven CC0, from Godot's assets/rocks_scan: decimated meshes + 1K colour / normal maps) ->
Assets/Runout/Art/Resources/RockScan, ready for plain HDRP Lit materials (RoadRocks.cs):
  <id>_col.png   colour with Godot's rock_scan.gdshader look baked in: contrast squeezed 0.6 toward its mean (deep cracks /
                 baked shadow read as black patches otherwise), saturation 0.15 (the hue comes from the material's country
                 tone), brightness evened to linear 0.19 (the raw scans are 0.04 .. 0.17)
  <id>_mask.png  HDRP mask map: R metal 0, G AO 1, B 0, A smoothness = 1 - the scan's roughness (Godot col.a)
  <id>_nrm.png   the normal map as it is (OpenGL, Y+, like Unity)
  *.glb          the meshes (LOD0 ~1600 tris, LOD1 ~360; horizontal radius 1, foot at -0.12), imported by glTFast
    python unity/Tools/prep_rock_scans.py
"""
import os, shutil
import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "..", "..", "godot", "assets", "rocks_scan")
DST = os.path.join(HERE, "..", "Assets", "Runout", "Art", "Resources", "RockScan")
MEAN, CONTRAST, SAT = 0.19, 0.6, 0.15
os.makedirs(DST, exist_ok=True)


def to_lin(c):
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def to_srgb(c):
    c = np.clip(c, 0, 1)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055)


for f in sorted(os.listdir(SRC)):
    p = os.path.join(SRC, f)
    if f.endswith(".glb") or f == "SOURCE.txt":
        shutil.copy(p, os.path.join(DST, f))
    elif f.endswith("_col.png"):
        a = np.asarray(Image.open(p).convert("RGBA")).astype(np.float64) / 255.0
        lin = to_lin(a[..., :3])
        lum = lin @ [0.2126, 0.7152, 0.0722]
        m = lum.mean()
        lum2 = m + (lum - m) * CONTRAST
        grey = lum2[..., None]
        hue = lin / np.maximum(lum[..., None], 1e-4) * grey
        out = grey + (hue - grey) * SAT
        out *= MEAN / max((out @ [0.2126, 0.7152, 0.0722]).mean(), 1e-4)
        Image.fromarray((to_srgb(out) * 255 + 0.5).astype(np.uint8), "RGB").save(os.path.join(DST, f))
        rough = a[..., 3]
        mask = np.stack([np.zeros_like(rough), np.ones_like(rough), np.zeros_like(rough), 1.0 - rough], -1)
        Image.fromarray((mask * 255 + 0.5).astype(np.uint8), "RGBA").save(os.path.join(DST, f.replace("_col", "_mask")))
        print(f, "mean %.3f -> %.3f" % (lum.mean(), MEAN))
    elif f.endswith("_nrm.png"):
        shutil.copy(p, os.path.join(DST, f))
print("wrote", os.path.abspath(DST))
