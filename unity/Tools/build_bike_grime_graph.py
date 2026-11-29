"""Builds Assets/Runout/Shaders/Bike/Resources/RunoutBikeGrime.shadergraph: the bike frame's paint with its dust and mud
(Game/Bike/BikeGrime.cs). HDRP's own "HDRP Lit" graph with its texture logic taken out, clear coat on, the normal output
in object space (no tangents needed: the bike's glb meshes have none), and one Custom Function
(Shaders/Bike/RunoutBikeGrime.hlsl) giving base colour, normal, smoothness, metal and coat mask.
Re-run after an HDRP upgrade:   python unity/Tools/build_bike_grime_graph.py [path/to/unity/project/with/Library]
"""
import glob, json, os, re, sys, uuid

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, ".."))
LIB = sys.argv[1] if len(sys.argv) > 1 else PROJECT
OUT_DIR = os.path.join(PROJECT, "Assets", "Runout", "Shaders", "Bike")
GRAPH_GUID = "6c1f2e9a4b7d4c3e8a5f0b2d9e6c7a14"
HLSL_GUID = "a4d7e2c9b1f84e6a9c3b5d0e7f2a8c61"

src = glob.glob(os.path.join(LIB, "Library", "PackageCache", "com.unity.render-pipelines.high-definition@*",
                             "Runtime", "RenderPipelineResources", "ShaderGraph", "HDRP Lit.shadergraph"))
if not src:
    sys.exit("no HDRP Lit graph under " + LIB + "/Library/PackageCache")
objs = [json.loads(o) for o in re.split(r"\n\n(?=\{)", open(src[0], encoding="utf-8").read().strip())]
ids = {o["m_ObjectId"]: o for o in objs}
g = objs[0]

# keep: the graph, its target / sub-target / data objects, the output blocks and their slots; drop every other node,
# the properties, keywords, groups, notes, edges
blocks = [o for o in objs if o["m_Type"].endswith("BlockNode")]
DROP_BLOCKS = {"SurfaceDescription.BentNormal", "SurfaceDescription.DepthOffset", "SurfaceDescription.AlphaClipThresholdShadow", "SurfaceDescription.AlphaClipThreshold"}
blocks = [b for b in blocks if b["m_SerializedDescriptor"] not in DROP_BLOCKS]
keep = set()
for b in blocks:
    keep.add(b["m_ObjectId"])
    for s in b["m_Slots"]:
        keep.add(s["m_Id"])
for o in objs:
    t = o["m_Type"]
    if ("HighDefinition.ShaderGraph" in t) or t.endswith("CategoryData"):
        keep.add(o["m_ObjectId"])
keep.add(g["m_ObjectId"])
objs = [o for o in objs if o["m_ObjectId"] in keep and "Universal" not in o["m_Type"]]
ids = {o["m_ObjectId"]: o for o in objs}
g["m_Properties"] = []; g["m_Keywords"] = []; g["m_Dropdowns"] = []
g["m_Nodes"] = [{"m_Id": b["m_ObjectId"]} for b in blocks]
g["m_GroupDatas"] = []; g["m_StickyNoteDatas"] = []; g["m_Edges"] = []
g["m_ActiveTargets"] = [t for t in g["m_ActiveTargets"] if t["m_Id"] in ids]
for o in objs:
    if o["m_Type"].endswith("CategoryData"):
        o["m_ChildObjectList"] = []
bid = {b["m_SerializedDescriptor"]: b["m_ObjectId"] for b in blocks}
g["m_VertexContext"]["m_Blocks"] = [x for x in g["m_VertexContext"]["m_Blocks"] if x["m_Id"] in ids]
g["m_FragmentContext"]["m_Blocks"] = [x for x in g["m_FragmentContext"]["m_Blocks"] if x["m_Id"] in ids]
g["m_Path"] = "Runout"
for o in objs:
    t = o["m_Type"]
    if t.endswith("SystemData"):
        o["m_DoubleSidedMode"] = 0
        o["m_AlphaTest"] = False
    if t.endswith("BuiltinData"):
        o["m_DepthOffset"] = False
        o["m_AlphaTestShadow"] = False
    if t.endswith("LightingData"):
        o["m_ReceiveDecals"] = True
        o["m_NormalDropOffSpace"] = 1   # object space
        o["m_SpecularAA"] = True        # the clear coat's mirror on thin tubes
    if t.endswith("HDLitData"):
        o["m_ClearCoat"] = True


def new_id():
    return uuid.uuid4().hex


def slot(kind, sid, name, out, value=None):
    o = {"m_SGVersion": 0, "m_Type": "UnityEditor.ShaderGraph." + kind, "m_ObjectId": new_id(), "m_Id": sid,
         "m_DisplayName": name, "m_SlotType": 1 if out else 0, "m_Hidden": False, "m_ShaderOutputName": name,
         "m_StageCapability": 3}
    if kind == "Vector1MaterialSlot":
        o.update({"m_Value": value or 0.0, "m_DefaultValue": 0.0, "m_Labels": [], "m_LiteralMode": False})
    else:
        n = {"Vector2MaterialSlot": 2, "Vector3MaterialSlot": 3, "Vector4MaterialSlot": 4}[kind]
        z = {k: 0.0 for k in "xyzw"[:n]}
        o.update({"m_Value": z, "m_DefaultValue": z, "m_Labels": []})
    objs.append(o)
    return o


def node(kind, name, x, y, slots, extra, ver=1):
    o = {"m_SGVersion": ver, "m_Type": "UnityEditor.ShaderGraph." + kind, "m_ObjectId": new_id(), "m_Group": {"m_Id": ""},
         "m_Name": name,
         "m_DrawState": {"m_Expanded": True, "m_Position": {"serializedVersion": "2", "x": x, "y": y, "width": 240.0, "height": 130.0}},
         "m_Slots": [{"m_Id": s["m_ObjectId"]} for s in slots], "synonyms": [], "m_Precision": 0, "m_PreviewExpanded": False,
         "m_DismissedVersion": 0, "m_PreviewMode": 0, "m_CustomColors": {"m_SerializableColors": []}}
    o.update(extra)
    objs.append(o)
    g["m_Nodes"].append({"m_Id": o["m_ObjectId"]})
    return o


def edge(a, aslot, b, bslot):
    g["m_Edges"].append({"m_OutputSlot": {"m_Node": {"m_Id": a["m_ObjectId"] if isinstance(a, dict) else a}, "m_SlotId": aslot},
                         "m_InputSlot": {"m_Node": {"m_Id": b if isinstance(b, str) else b["m_ObjectId"]}, "m_SlotId": bslot}})


def uvnode(ch, x, y):
    return node("UVNode", "UV%d" % ch, x, y, [slot("Vector4MaterialSlot", 0, "Out", True)], {"m_OutputChannel": ch}, ver=0)


# the normal block in object space (was NormalTS) and a Coat Mask block (cloned from Metallic's)
for b in blocks:
    if b["m_SerializedDescriptor"] == "SurfaceDescription.NormalTS":
        b["m_SerializedDescriptor"] = "SurfaceDescription.NormalOS"; b["m_Name"] = "SurfaceDescription.NormalOS"
        s = ids[b["m_Slots"][0]["m_Id"]]
        s["m_DisplayName"] = "Normal (Object Space)"; s["m_ShaderOutputName"] = "NormalOS"; s["m_Space"] = 0
met = [b for b in blocks if b["m_SerializedDescriptor"] == "SurfaceDescription.Metallic"][0]
coat = json.loads(json.dumps(met)); coat["m_ObjectId"] = new_id()
coat["m_SerializedDescriptor"] = "SurfaceDescription.CoatMask"; coat["m_Name"] = "SurfaceDescription.CoatMask"
cs = json.loads(json.dumps(ids[met["m_Slots"][0]["m_Id"]])); cs["m_ObjectId"] = new_id()
cs["m_DisplayName"] = "Coat Mask"; cs["m_ShaderOutputName"] = "CoatMask"; cs["m_Value"] = 1.0; cs["m_DefaultValue"] = 0.0
coat["m_Slots"] = [{"m_Id": cs["m_ObjectId"]}]
objs.append(coat); objs.append(cs); ids[coat["m_ObjectId"]] = coat; ids[cs["m_ObjectId"]] = cs
g["m_Nodes"].append({"m_Id": coat["m_ObjectId"]})
g["m_FragmentContext"]["m_Blocks"].append({"m_Id": coat["m_ObjectId"]})
bid = {b["m_SerializedDescriptor"]: b["m_ObjectId"] for b in blocks}
bid["SurfaceDescription.CoatMask"] = coat["m_ObjectId"]

# the part's own look, per material (BikeGrime.cs copies them from its HDRP/Lit material): graph properties, so they sit
# in the UnityPerMaterial constant buffer; RunoutBikeGrime.hlsl reads them by name (not declared there)
def prop_common(kind, ver, name, ref):
    return {"m_SGVersion": ver, "m_Type": "UnityEditor.ShaderGraph.Internal." + kind, "m_ObjectId": new_id(),
            "m_Guid": {"m_GuidSerialized": str(uuid.uuid4())}, "m_Name": name, "m_DefaultRefNameVersion": 1,
            "m_RefNameGeneratedByDisplayName": name, "m_DefaultReferenceName": ref, "m_OverrideReferenceName": ref,
            "m_GeneratePropertyBlock": True, "m_UseCustomSlotLabel": False, "m_CustomSlotLabel": "", "m_DismissedVersion": 0,
            "m_Precision": 0, "overrideHLSLDeclaration": False, "hlslDeclarationOverride": 0, "m_Hidden": False,
            "m_PerRendererData": False, "m_customAttributes": []}


def vec4_prop(name, ref, v):
    o = prop_common("Vector4ShaderProperty", 1, name, ref)
    o["m_Value"] = {"x": v[0], "y": v[1], "z": v[2], "w": v[3]}
    return o


def tex_prop(name, ref, default_type):
    o = prop_common("Texture2DShaderProperty", 0, name, ref)
    o.update({"m_Value": {"m_SerializedTexture": "", "m_Guid": ""}, "isMainTexture": False, "useTilingAndOffset": False,
              "useTexelSize": False, "m_Modifiable": True, "m_DefaultType": default_type})
    return o


cat = [o for o in objs if o["m_Type"].endswith("CategoryData")]
for pr in (vec4_prop("Base", "_GBase", (0.5, 0.5, 0.5, 0.0)), vec4_prop("Remap", "_GRemap", (0.0, 0.0, 0.5, 0.5)),
           vec4_prop("Tile", "_GTile", (10.0, 0.0, 0.0, 0.0)), vec4_prop("Stick", "_GStick", (1.0, 1.0, 0.0, 0.0)),
           tex_prop("Color Map", "_GColorMap", 0), tex_prop("Mask Map", "_GMaskMap", 0), tex_prop("Normal Map", "_GNormalMap", 3)):
    objs.append(pr)
    g["m_Properties"].append({"m_Id": pr["m_ObjectId"]})
    if cat:
        cat[0]["m_ChildObjectList"].append({"m_Id": pr["m_ObjectId"]})

fin = [slot("Vector3MaterialSlot", 1, "Pos", False), slot("Vector3MaterialSlot", 2, "Nrm", False),
       slot("Vector4MaterialSlot", 3, "VC", False)]
fout = [slot("Vector3MaterialSlot", 10, "BaseColor", True), slot("Vector3MaterialSlot", 11, "NormalOS", True),
        slot("Vector1MaterialSlot", 12, "Smoothness", True), slot("Vector1MaterialSlot", 13, "Metallic", True),
        slot("Vector1MaterialSlot", 14, "CoatMask", True)]
ff = node("CustomFunctionNode", "RunoutBikeGrime (Custom Function)", -700.0, 200.0, fin + fout,
          {"synonyms": ["code", "HLSL"], "m_SourceType": 0, "m_FunctionName": "RunoutBikeGrime",
           "m_FunctionSource": HLSL_GUID, "m_FunctionSourceUsePragmas": True, "m_FunctionBody": ""})
pos = node("PositionNode", "Position (Object)", -1000.0, 100.0, [slot("Vector3MaterialSlot", 0, "Out", True)],
           {"synonyms": ["location"], "m_Space": 0, "m_PositionSource": 0})
nrm = node("NormalVectorNode", "Normal (Object)", -1000.0, 200.0, [slot("Vector3MaterialSlot", 0, "Out", True)], {"m_Space": 0})
vc = node("VertexColorNode", "Vertex Color", -1000.0, 300.0, [slot("Vector4MaterialSlot", 0, "Out", True)], {}, ver=0)
edge(pos, 0, ff, 1); edge(nrm, 0, ff, 2); edge(vc, 0, ff, 3)
edge(ff, 10, bid["SurfaceDescription.BaseColor"], 0)
edge(ff, 11, bid["SurfaceDescription.NormalOS"], 0)
edge(ff, 12, bid["SurfaceDescription.Smoothness"], 0)
edge(ff, 13, bid["SurfaceDescription.Metallic"], 0)
edge(ff, 14, bid["SurfaceDescription.CoatMask"], 0)

res = os.path.join(OUT_DIR, "Resources")
os.makedirs(res, exist_ok=True)
out = os.path.join(res, "RunoutBikeGrime.shadergraph")
with open(out, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n\n".join(json.dumps(o, indent=4) for o in objs) + "\n")
with open(out + ".meta", "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nScriptedImporter:\n  internalIDToNameTable: []\n  externalObjects: {}\n"
            "  serializedVersion: 2\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
            "  script: {fileID: 11500000, guid: 625f186215c104763be7675aa2d941aa, type: 3}\n" % GRAPH_GUID)
with open(os.path.join(OUT_DIR, "RunoutBikeGrime.hlsl.meta"), "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nShaderIncludeImporter:\n  externalObjects: {}\n  userData: \n"
            "  assetBundleName: \n  assetBundleVariant: \n" % HLSL_GUID)
for d in (OUT_DIR, res):
    if not os.path.exists(d + ".meta"):
        with open(d + ".meta", "w", newline="\n") as f:
            f.write("fileFormatVersion: 2\nguid: %s\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {}\n  userData: \n"
                    "  assetBundleName: \n  assetBundleVariant: \n" % uuid.uuid4().hex)
print("wrote", out, "from", src[0], "-", len(objs), "objects")
