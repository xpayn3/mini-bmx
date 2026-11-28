"""Builds Assets/Runout/Shaders/Terrain/RunoutTerrain.shadergraph: HDRP's own terrain Shader Graph ("Terrain Standard
8 Layers", the Terrain Lit target) with our road on top as one Custom Function node (RunoutRoad.hlsl) between the
layer blend and the outputs. Re-run after an HDRP upgrade (it reads the graph from the project's Library/PackageCache):

    python unity/Tools/build_terrain_graph.py [path/to/unity/project/with/Library]

What it changes in HDRP's graph: the five outputs (base colour, normal, smoothness, occlusion; metallic stays) go
through RunoutRoad, which also gets the pixel's absolute + camera-relative world position, the world normal and the
terrain UV; height blending is switched on (stones stand out of the dirt between Unity layers too); the URP target
(not installed) is dropped. The graph's GUID and the hlsl's are fixed, so materials keep pointing at them.
"""
import glob, json, os, re, sys, uuid

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, ".."))
LIB = sys.argv[1] if len(sys.argv) > 1 else PROJECT
OUT_DIR = os.path.join(PROJECT, "Assets", "Runout", "Shaders", "Terrain")
GRAPH_GUID = "6b1f3c2e9a7d4e5f8c0a1b2d3e4f5a61"
HLSL_GUID = "a7c3e1f05b2d4c6e9f8a0b1c2d3e4f52"
HEX_SUB_GUID = "c4d2e8a91f3b4a7c8e6d5b0a9f1e2d73"   # RunoutLayerHex.shadersubgraph
HEX_HLSL_GUID = "e9b1a3c57d2f4e8a9c0b6d1f2a3e4b85"  # RunoutHexTile.hlsl
LAYER_STANDARD_GUID = "14f7847555748494e8b3e5cbc8afd15e"  # Shader Graph's terrain "Layer Standard"

src = glob.glob(os.path.join(LIB, "Library", "PackageCache", "com.unity.render-pipelines.high-definition@*",
                             "Runtime", "RenderPipelineResources", "ShaderGraph", "Terrain Standard 8 Layers.shadergraph"))
if not src:
    sys.exit("no HDRP terrain graph under " + LIB + "/Library/PackageCache (open the project in Unity once)")
text = open(src[0], encoding="utf-8").read()
objs = [json.loads(o) for o in re.split(r"\n\n(?=\{)", text.strip())]
ids = {o["m_ObjectId"]: o for o in objs}
g = objs[0]
assert g["m_Type"] == "UnityEditor.ShaderGraph.GraphData"


def new_id():
    return uuid.uuid4().hex


def slot(kind, sid, name, out, value=None):
    o = {"m_SGVersion": 0, "m_Type": "UnityEditor.ShaderGraph." + kind, "m_ObjectId": new_id(), "m_Id": sid,
         "m_DisplayName": name, "m_SlotType": 1 if out else 0, "m_Hidden": False, "m_ShaderOutputName": name,
         "m_StageCapability": 3}
    if kind == "Vector1MaterialSlot":
        o.update({"m_Value": value or 0.0, "m_DefaultValue": 0.0, "m_Labels": [], "m_LiteralMode": False})
    elif kind == "Vector2MaterialSlot":
        z = {"x": 0.0, "y": 0.0}
        o.update({"m_Value": z, "m_DefaultValue": z, "m_Labels": []})
    elif kind == "Vector3MaterialSlot":
        z = {"x": 0.0, "y": 0.0, "z": 0.0}
        o.update({"m_Value": z, "m_DefaultValue": z, "m_Labels": []})
    elif kind == "Vector4MaterialSlot":
        z = {"x": 0.0, "y": 0.0, "z": 0.0, "w": 0.0}
        o.update({"m_Value": z, "m_DefaultValue": z, "m_Labels": []})
    objs.append(o)
    return o


def node(kind, name, x, y, slots, extra):
    o = {"m_SGVersion": 1, "m_Type": "UnityEditor.ShaderGraph." + kind, "m_ObjectId": new_id(), "m_Group": {"m_Id": ""},
         "m_Name": name,
         "m_DrawState": {"m_Expanded": True, "m_Position": {"serializedVersion": "2", "x": x, "y": y, "width": 260.0, "height": 140.0}},
         "m_Slots": [{"m_Id": s["m_ObjectId"]} for s in slots], "synonyms": [], "m_Precision": 0, "m_PreviewExpanded": False,
         "m_DismissedVersion": 0, "m_PreviewMode": 0, "m_CustomColors": {"m_SerializableColors": []}}
    o.update(extra)
    objs.append(o)
    g["m_Nodes"].append({"m_Id": o["m_ObjectId"]})
    return o


def edge(a, aslot, b, bslot):
    g["m_Edges"].append({"m_OutputSlot": {"m_Node": {"m_Id": a}, "m_SlotId": aslot},
                         "m_InputSlot": {"m_Node": {"m_Id": b}, "m_SlotId": bslot}})


blocks = {o["m_SerializedDescriptor"]: o["m_ObjectId"] for o in objs if o["m_Type"].endswith("BlockNode")}
want = {"SurfaceDescription.BaseColor": 0, "SurfaceDescription.NormalTS": 1, "SurfaceDescription.Smoothness": 2,
        "SurfaceDescription.Occlusion": 3}
# what feeds each output now (HDRP's layer blend)
feeds = {}
keep = []
for e in g["m_Edges"]:
    b = e["m_InputSlot"]["m_Node"]["m_Id"]
    d = next((k for k, v in blocks.items() if v == b), None)
    if d in want:
        feeds[d] = (e["m_OutputSlot"]["m_Node"]["m_Id"], e["m_OutputSlot"]["m_SlotId"])
    else:
        keep.append(e)
assert len(feeds) == 4, feeds
g["m_Edges"] = keep

# the road node
ins = [slot("Vector3MaterialSlot", 1, "BaseColor", False), slot("Vector3MaterialSlot", 2, "NormalTS", False),
       slot("Vector1MaterialSlot", 3, "Smoothness", False), slot("Vector1MaterialSlot", 4, "Occlusion", False, 1.0),
       slot("Vector1MaterialSlot", 9, "LandHeight", False, 0.5),
       slot("Vector3MaterialSlot", 5, "PosAbs", False), slot("Vector3MaterialSlot", 6, "PosRWS", False),
       slot("Vector3MaterialSlot", 7, "NormalWS", False), slot("Vector2MaterialSlot", 8, "UV", False)]
outs = [slot("Vector3MaterialSlot", 10, "OutColor", True), slot("Vector3MaterialSlot", 11, "OutNormal", True),
        slot("Vector1MaterialSlot", 12, "OutSmooth", True), slot("Vector1MaterialSlot", 13, "OutAO", True)]
road = node("CustomFunctionNode", "RunoutRoad (Custom Function)", 1500.0, -900.0, ins + outs,
            {"synonyms": ["code", "HLSL"], "m_SourceType": 0, "m_FunctionName": "RunoutRoad",
             "m_FunctionSource": HLSL_GUID, "m_FunctionSourceUsePragmas": True, "m_FunctionBody": ""})
road["m_SGVersion"] = 1

for d, i in want.items():
    n, s = feeds[d]
    edge(n, s, road["m_ObjectId"], i + 1)
    edge(road["m_ObjectId"], 10 + i, blocks[d], 0)
# the land layers' blended height (Unpack Material's Height): the dirt / land edge blends through the land's real relief
unpack = feeds["SurfaceDescription.BaseColor"][0]
edge(unpack, 5, road["m_ObjectId"], 9)

pa = node("PositionNode", "Position (Absolute World)", 1100.0, -1100.0, [slot("Vector3MaterialSlot", 0, "Out", True)],
          {"synonyms": ["location"], "m_Space": 4, "m_PositionSource": 0})
pr = node("PositionNode", "Position (World, camera-relative)", 1100.0, -960.0, [slot("Vector3MaterialSlot", 0, "Out", True)],
          {"synonyms": ["location"], "m_Space": 2, "m_PositionSource": 0})
nw = node("NormalVectorNode", "Normal Vector (World)", 1100.0, -820.0, [slot("Vector3MaterialSlot", 0, "Out", True)],
          {"m_Space": 2})
uv = node("UVNode", "UV", 1100.0, -680.0, [slot("Vector4MaterialSlot", 0, "Out", True)], {"m_OutputChannel": 0})
uv["m_SGVersion"] = 0
edge(pa["m_ObjectId"], 0, road["m_ObjectId"], 5)
edge(pr["m_ObjectId"], 0, road["m_ObjectId"], 6)
edge(nw["m_ObjectId"], 0, road["m_ObjectId"], 7)
edge(uv["m_ObjectId"], 0, road["m_ObjectId"], 8)

# height blend on; no URP target
for o in objs:
    if o["m_Type"].endswith("HighDefinition.ShaderGraph.TerrainLitData"):
        o["m_EnableHeightBlened"] = True
        o["m_HeightTransition"] = 0.25
    # no decals on the ground: HDRP 17.3's terrain graph code calls ApplyDecalToSurfaceData with the wrong arguments when
    # the HDRP asset uses decal surface gradients (ours does) and doesn't compile. Our tyre marks / blood go in the road
    # shader's own data, so nothing is lost
    if o["m_Type"].endswith("HighDefinition.ShaderGraph.LightingData"):
        o["m_ReceiveDecals"] = False
urp = [o["m_ObjectId"] for o in objs if "Universal" in o["m_Type"]]
objs = [o for o in objs if o["m_ObjectId"] not in urp]
g["m_ActiveTargets"] = [t for t in g["m_ActiveTargets"] if t["m_Id"] in {o["m_ObjectId"] for o in objs}]
g["m_Path"] = "Runout"

# the land layers hex-tiled (no repeats lining up into a grid from afar): our copy of "Layer Standard" whose three texture
# samples are RunoutHexTile.hlsl custom functions, same slots, so the 8 layer nodes only change which sub graph they use
lsrc = glob.glob(os.path.join(LIB, "Library", "PackageCache", "com.unity.shadergraph@*", "GraphTemplates", "Subgraphs",
                              "Terrain", "Layer Standard.shadersubgraph"))
if not lsrc:
    sys.exit("no Shader Graph 'Layer Standard' sub graph under " + LIB)
lobjs = [json.loads(o) for o in re.split(r"\n\n(?=\{)", open(lsrc[0], encoding="utf-8").read().strip())]
lids = {o["m_ObjectId"]: o for o in lobjs}
n_hex = 0
for o in lobjs:
    if not o["m_Type"].endswith("SampleTexture2DNode"):
        continue
    normal = o.get("m_TextureType", 0) == 1
    keep_slots = []
    for sref in o["m_Slots"]:
        so = lids[sref["m_Id"]]
        if so["m_Id"] in (4, 5, 6):
            continue   # R, G, B: not wired in Layer Standard
        if so["m_Type"].endswith("UVMaterialSlot"):
            so["m_Type"] = "UnityEditor.ShaderGraph.Vector2MaterialSlot"
            for k in ("m_Channel",):
                so.pop(k, None)
            so["m_Value"] = {"x": 0.0, "y": 0.0}
            so["m_DefaultValue"] = {"x": 0.0, "y": 0.0}
            so["m_Labels"] = []
        keep_slots.append(sref)
    # inputs first (Texture, UV, Sampler), then outputs (RGBA, A): the HLSL function's argument order
    order = {1: 0, 2: 1, 3: 2, 0: 3, 7: 4}
    keep_slots.sort(key=lambda r: order[lids[r["m_Id"]]["m_Id"]])
    for k in ("m_TextureType", "m_NormalMapSpace", "m_EnableGlobalMipBias", "m_MipSamplingMode"):
        o.pop(k, None)
    o.update({"m_Type": "UnityEditor.ShaderGraph.CustomFunctionNode", "m_SGVersion": 1, "m_Slots": keep_slots,
              "m_Name": "RunoutHex (Custom Function)", "synonyms": ["code", "HLSL"], "m_SourceType": 0,
              "m_FunctionName": "RunoutHexNormal" if normal else "RunoutHex", "m_FunctionSource": HEX_HLSL_GUID,
              "m_FunctionSourceUsePragmas": True, "m_FunctionBody": ""})
    n_hex += 1
assert n_hex == 3, n_hex
lobjs = [o for o in lobjs if not (o["m_Type"].endswith("Vector1MaterialSlot") and o.get("m_Id") in (4, 5, 6)
                                  and o["m_ObjectId"] not in {r["m_Id"] for n in lobjs if "m_Slots" in n for r in n["m_Slots"]})]
for o in objs:
    if o["m_Type"].endswith("SubGraphNode") and LAYER_STANDARD_GUID in o["m_SerializedSubGraph"]:
        o["m_SerializedSubGraph"] = o["m_SerializedSubGraph"].replace(LAYER_STANDARD_GUID, HEX_SUB_GUID)

os.makedirs(OUT_DIR, exist_ok=True)
out = os.path.join(OUT_DIR, "RunoutTerrain.shadergraph")
with open(out, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n\n".join(json.dumps(o, indent=4) for o in objs) + "\n")
with open(out + ".meta", "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nScriptedImporter:\n  internalIDToNameTable: []\n  externalObjects: {}\n"
            "  serializedVersion: 2\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
            "  script: {fileID: 11500000, guid: 625f186215c104763be7675aa2d941aa, type: 3}\n" % GRAPH_GUID)
hl = os.path.join(OUT_DIR, "RunoutRoad.hlsl.meta")
with open(hl, "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nShaderIncludeImporter:\n  externalObjects: {}\n  userData: \n"
            "  assetBundleName: \n  assetBundleVariant: \n" % HLSL_GUID)
sub = os.path.join(OUT_DIR, "RunoutLayerHex.shadersubgraph")
with open(sub, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n\n".join(json.dumps(o, indent=4) for o in lobjs) + "\n")
with open(sub + ".meta", "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nScriptedImporter:\n  internalIDToNameTable: []\n  externalObjects: {}\n"
            "  serializedVersion: 2\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
            "  script: {fileID: 11500000, guid: 60072b568d64c40a485e0fc55012dc9f, type: 3}\n" % HEX_SUB_GUID)
with open(os.path.join(OUT_DIR, "RunoutHexTile.hlsl.meta"), "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nShaderIncludeImporter:\n  externalObjects: {}\n  userData: \n"
            "  assetBundleName: \n  assetBundleVariant: \n" % HEX_HLSL_GUID)
print("wrote", out, "+", sub, "from", src[0])
