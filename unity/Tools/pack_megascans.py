"""Pack Megascans downloads (Fab) into the texture layout HDRP's Lit shader reads.

    python unity/Tools/pack_megascans.py unity/MegascansSrc unity/Assets/Runout/Art/Megascans

unity/MegascansSrc/<asset>/ = one unzipped download (outside Assets: Unity never imports the raw maps). For each,
Assets/Runout/Art/Megascans/<asset>/ gets the meshes (see copy_meshes) and:
    col.png    base colour (sRGB) + opacity in A (255 when the asset has none)
    nrm.png    normal map, OpenGL convention (Unity's); the UE (T_*_N) and classic packs already are, the 3D-asset
               glTF downloads (lowercase _normal) are DirectX: their green is flipped
    mask.png   HDRP mask map: R metallic, G ambient occlusion, B detail mask (1), A smoothness (1 - roughness)
    thick.png  HDRP thickness (1 - translucency), only for assets with a translucency map (leaves, grass)
    bcol.png / bnrm.png / bthick.png   the same for the billboard LOD, when the download has billboard maps

Reads every layout Fab hands out:
    classic  <Name>_2K_BaseColor.jpg, _Opacity, _Normal, _Roughness, _AO, _Translucency (+ Billboard_ versions)
    UE       Textures/T_<id>_2K_B-O.png / _B / _N (DirectX) / _ORT (AO, rough, translucency) / _ORM,
             Billboard_B-O / Billboard_N-T (normal + translucency in A)
    glTF     textures/<Name>_2K_albedo / _normal / _orm (glTF: R occlusion, G roughness, B metallic)

Colours stay as Megascans calibrated them, except the classic FBX leaf packs, whose colour maps come out ~10x darker
than a real leaf (and than the UE / glTF packs of the same plants): those are lifted to a linear mean of LIFT_TO.
Re-run after adding a download (rm -r <asset>/_unity to force one); files are only rewritten when sources are newer.
"""
import glob, os, re, sys
import numpy as np
from PIL import Image

OUT = None
MAX = 2048  # cap: 4K maps (TONDACH grass sets) are halved, vegetation doesn't need more


def find(folder, pattern):
    for f in sorted(glob.glob(os.path.join(folder, "**", "*"), recursive=True)):
        if "_unity" in f:
            continue
        if os.path.isfile(f) and re.search(pattern, os.path.basename(f), re.I):
            return f
    return None


def load(path, size=None, mode="RGB"):
    im = Image.open(path)
    im = im.convert(mode)
    if size and im.size != size:
        im = im.resize(size, Image.LANCZOS)
    elif not size and max(im.size) > MAX:
        k = MAX / max(im.size)
        im = im.resize((int(im.size[0] * k), int(im.size[1] * k)), Image.LANCZOS)
    return im


def chan(path, size, c):
    """One channel of a map as float 0..1 (single-channel JPGs keep their value in every channel)."""
    a = np.asarray(load(path, size, "RGB"), dtype=np.float32) / 255.0
    return a[..., c]


def save(arr, path):
    arr = np.clip(arr * 255.0 + 0.5, 0, 255).astype(np.uint8)
    Image.fromarray(arr).save(path, optimize=False, compress_level=4)


def newer(dst, srcs):
    if not os.path.exists(dst):
        return True
    t = os.path.getmtime(dst)
    return any(s and os.path.getmtime(s) > t for s in srcs)


LIFT_BELOW = 0.025  # linear mean albedo of the opaque texels; the classic FBX leaf packs come out at ~0.005-0.017
LIFT_TO = 0.07      # a real green leaf / the UE + glTF packs of the same plants are ~0.07-0.1


def to_lin(c):
    return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)


def to_srgb(c):
    c = np.clip(c, 0, 1)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055)


_gain = {}


def lift(folder, rgba, bill):
    """Only ever lifted, never darkened; the billboard gets the main map's gain so the LODs match."""
    if not bill:
        m = rgba[..., 3] > 0.5
        lin = to_lin(rgba[..., :3])
        mean = float(lin[m].mean()) if m.any() else 1.0
        _gain[folder] = LIFT_TO / mean if mean < LIFT_BELOW else 1.0
    g = _gain.get(folder, 1.0)
    if g != 1.0:
        rgba = rgba.copy()
        rgba[..., :3] = to_srgb(to_lin(rgba[..., :3]) * g)
    return rgba, g


def pack(folder, bill):
    pre = r"Billboard_" if bill else r"(?<!Billboard_)"
    out = OUT
    tag = "b" if bill else ""
    # colour + opacity
    bo = find(folder, r"^T_.*_\d+K_%sB-O\.png$" % pre)
    b = bo or find(folder, r"^T_.*_\d+K_%sB\.png$" % pre) \
        or find(folder, r"_\d+K_%sBaseColor\.(jpg|png)$" % pre) \
        or (None if bill else find(folder, r"_\d+K_(albedo|basecolor|diffuse)\.(jpe?g|png)$"))
    if not b:
        return False
    op = None if bo else find(folder, r"_\d+K_%sOpacity\.(jpg|png)$" % pre)
    n = find(folder, r"^T_.*_\d+K_%sN(-T)?\.png$" % pre)
    ue_n = bool(n)
    n = n or find(folder, r"_\d+K_%sNormal\.(jpg|png)$" % pre) or (None if bill else find(folder, r"_\d+K_normal\.(jpe?g|png)$"))
    # the 3D-asset glTF downloads (boulders, the stumps' glb: lowercase "_normal") carry DirectX-style normals (green
    # down), measured: their slopes only add up to a surface with green flipped; the UE (T_*_N) and classic ("_Normal")
    # packs are already OpenGL (Unity's). (find() ignores case: tell them apart by the name as written)
    gl_dx = bool(n) and not ue_n and not bill and "_normal." in os.path.basename(n)
    ort = None if bill else find(folder, r"^T_.*_\d+K_OR[TM]\.png$")
    orm = None if bill else find(folder, r"_\d+K_orm\.png$")
    rough = None if bill else find(folder, r"_\d+K_Roughness\.(jpg|png)$")
    ao = None if bill else find(folder, r"_\d+K_AO\.(jpg|png)$")
    tr = find(folder, r"_\d+K_%sTranslucency\.(jpg|png)$" % pre)
    srcs = [b, op, n, ort, orm, rough, ao, tr]
    os.makedirs(out, exist_ok=True)
    col_p = os.path.join(out, tag + "col.png")
    if not newer(col_p, srcs):
        return True

    base = load(b, None, "RGBA" if bo else "RGB")
    size = base.size
    rgba = np.asarray(base, dtype=np.float32) / 255.0
    if rgba.shape[2] == 3:
        a = chan(op, size, 0) if op else np.ones(rgba.shape[:2], np.float32)
        rgba = np.dstack([rgba, a])
    rgba, gain = lift(folder, rgba, bill)
    save(rgba, col_p)

    if n:
        nr = np.asarray(load(n, size, "RGB"), dtype=np.float32) / 255.0
        if gl_dx:
            nr[..., 1] = 1.0 - nr[..., 1]
        save(nr, os.path.join(out, tag + "nrm.png"))

    trans = None
    if tr:
        trans = chan(tr, size, 0)
    elif n and ue_n and bill:  # Billboard_N-T: translucency in the normal's alpha
        im = Image.open(n)
        if im.mode == "RGBA":
            trans = np.asarray(load(n, size, "RGBA"), dtype=np.float32)[..., 3] / 255.0

    if not bill:
        h, w = rgba.shape[:2]
        metal = np.zeros((h, w), np.float32)
        occ = np.ones((h, w), np.float32)
        r = np.full((h, w), 0.8, np.float32)
        if ort:
            occ, r = chan(ort, size, 0), chan(ort, size, 1)
            if re.search(r"_ORT\.png$", ort):
                trans = chan(ort, size, 2)
            else:
                metal = chan(ort, size, 2)
        elif orm:
            occ, r, metal = chan(orm, size, 0), chan(orm, size, 1), chan(orm, size, 2)
        else:
            if rough:
                r = chan(rough, size, 0)
            if ao:
                occ = chan(ao, size, 0)
        save(np.dstack([metal, occ, np.ones((h, w), np.float32), 1.0 - r]), os.path.join(out, "mask.png"))

    if trans is not None:
        t = 1.0 - trans
        save(np.dstack([t, t, t]), os.path.join(out, tag + "thick.png"))
    print("PACK", os.path.basename(folder), "billboard" if bill else "main", size,
          "opacity" if (bo or op) else "", "translucent" if trans is not None else "", "flipG" if gl_dx else "",
          "lift x%.1f" % gain if gain != 1.0 else "")
    return True


def unpack_glb(folder):
    """A .glb download (the stumps) embeds its maps: write them out as textures/<name>_2K_albedo / _orm / _normal."""
    import json, struct
    for f in glob.glob(os.path.join(folder, "*.glb")):
        d = open(f, "rb").read()
        jl = struct.unpack_from("<I", d, 12)[0]
        j = json.loads(d[20:20 + jl])
        bin0 = 20 + jl + 8
        m = j["materials"][0]
        roles = {m["pbrMetallicRoughness"]["baseColorTexture"]["index"]: "albedo",
                 m["pbrMetallicRoughness"]["metallicRoughnessTexture"]["index"]: "orm",
                 m["normalTexture"]["index"]: "normal"}
        stem = os.path.splitext(os.path.basename(f))[0]
        os.makedirs(os.path.join(folder, "textures"), exist_ok=True)
        for ti, role in roles.items():
            img = j["images"][j["textures"][ti]["source"]]
            bv = j["bufferViews"][img["bufferView"]]
            ext = ".png" if img.get("mimeType") == "image/png" else ".jpeg"
            dst = os.path.join(folder, "textures", "%s_2K_%s%s" % (stem, role, ext))
            if not os.path.exists(dst):
                o = bin0 + bv.get("byteOffset", 0)
                open(dst, "wb").write(d[o:o + bv["byteLength"]])


def copy_meshes(folder, dst):
    """FBX / glb copied as they are; a .gltf (the UE 'standard/*_nonUE.gltf' or a plain glTF download) gets its
    images / textures stripped (our HDRP materials replace them, and Unity then needn't import the raw maps) and
    its .bin copied beside it. Material names are kept: the importer tells the billboard LOD by them."""
    import json, shutil
    for f in glob.glob(os.path.join(folder, "*.fbx")) + glob.glob(os.path.join(folder, "*.glb")):
        d = os.path.join(dst, os.path.basename(f))
        if newer(d, [f]):
            shutil.copy2(f, d)
    gl = glob.glob(os.path.join(folder, "standard", "*_nonUE.gltf")) or glob.glob(os.path.join(folder, "*.gltf"))
    for f in gl:
        j = json.load(open(f))
        for b in j.get("buffers", []):
            src = os.path.normpath(os.path.join(os.path.dirname(f), b["uri"]))
            b["uri"] = os.path.basename(src)
            if newer(os.path.join(dst, b["uri"]), [src]):
                shutil.copy2(src, os.path.join(dst, b["uri"]))
        for k in ("images", "textures", "samplers"):
            j.pop(k, None)
        for m in j.get("materials", []):
            pbr = m.get("pbrMetallicRoughness", {})
            for t in ("baseColorTexture", "metallicRoughnessTexture"):
                pbr.pop(t, None)
            for t in ("normalTexture", "occlusionTexture", "emissiveTexture"):
                m.pop(t, None)
            m.pop("extras", None)
        name = os.path.basename(f).replace("_nonUE", "")
        json.dump(j, open(os.path.join(dst, name), "w"))


def main():
    src, dst_root = sys.argv[1], sys.argv[2]
    for folder in sorted(glob.glob(os.path.join(src, "*"))):
        if not os.path.isdir(folder):
            continue
        unpack_glb(folder)
        dst = os.path.join(dst_root, os.path.basename(folder))
        global OUT
        OUT = dst
        os.makedirs(dst, exist_ok=True)
        if pack(folder, False):
            pack(folder, True)
            copy_meshes(folder, dst)
        else:
            print("SKIP", os.path.basename(folder), "(no base colour found)")


if __name__ == "__main__":
    main()
