"""Builds Assets/Runout/Shaders/Marking/Resources/RunoutMarking.shadergraph: the trail marking's material (race tape, stakes,
feather flags; World/Ground/MarkBake.cs). HDRP's own "HDRP Lit" graph with its texture logic taken out, double-sided, and
two Custom Functions (Shaders/Marking/RunoutMarking.hlsl): RunoutMarkingVertex moves the tape / flags in the wind (vertex
Position + Normal), RunoutMarkingSurface gives their colour (tape vertex colours, the flag print, the black pole).
Re-run after an HDRP upgrade:   python unity/Tools/build_marking_graph.py [path/to/unity/project/with/Library]
"""
import glob, json, os, re, sys, uuid

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.abspath(os.path.join(HERE, ".."))
LIB = sys.argv[1] if len(sys.argv) > 1 else PROJECT
OUT_DIR = os.path.join(PROJECT, "Assets", "Runout", "Shaders", "Marking")
GRAPH_GUID = "3d7a9c1e5b2f4a8d9e0c6b1a7f2e4d95"
HLSL_GUID = "8b2e4f6a1c3d4e5f9a0b7c6d5e4f3a21"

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
DROP_BLOCKS = {"SurfaceDescription.DepthOffset", "SurfaceDescription.AlphaClipThresholdShadow", "SurfaceDescription.AlphaClipThreshold"}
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
        o["m_DoubleSidedMode"] = 1      # the tape and the flag cloth are one sheet
        o["m_AlphaTest"] = False
    if t.endswith("BuiltinData"):
        o["m_DepthOffset"] = False
        o["m_AlphaTestShadow"] = False
    if t.endswith("LightingData"):
        o["m_ReceiveDecals"] = False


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


# vertex: the wind
vin = [slot("Vector3MaterialSlot", 1, "Pos", False), slot("Vector3MaterialSlot", 2, "Nrm", False),
       slot("Vector4MaterialSlot", 3, "UV0", False), slot("Vector4MaterialSlot", 4, "UV1", False),
       slot("Vector4MaterialSlot", 5, "UV2", False), slot("Vector4MaterialSlot", 6, "UV3", False)]
vout = [slot("Vector3MaterialSlot", 10, "OutPos", True), slot("Vector3MaterialSlot", 11, "OutNrm", True)]
vf = node("CustomFunctionNode", "RunoutMarkingVertex (Custom Function)", -700.0, -300.0, vin + vout,
          {"synonyms": ["code", "HLSL"], "m_SourceType": 0, "m_FunctionName": "RunoutMarkingVertex",
           "m_FunctionSource": HLSL_GUID, "m_FunctionSourceUsePragmas": True, "m_FunctionBody": ""})
pos = node("PositionNode", "Position (Object)", -1000.0, -400.0, [slot("Vector3MaterialSlot", 0, "Out", True)],
           {"synonyms": ["location"], "m_Space": 0, "m_PositionSource": 0})
nrm = node("NormalVectorNode", "Normal (Object)", -1000.0, -300.0, [slot("Vector3MaterialSlot", 0, "Out", True)], {"m_Space": 0})
edge(pos, 0, vf, 1); edge(nrm, 0, vf, 2)
for ch in range(4):
    edge(uvnode(ch, -1000.0, -200.0 + ch * 90), 0, vf, 3 + ch)
edge(vf, 10, bid["VertexDescription.Position"], 0)
edge(vf, 11, bid["VertexDescription.Normal"], 0)

# fragment: the colours
fin = [slot("Vector4MaterialSlot", 1, "Color", False), slot("Vector4MaterialSlot", 2, "UV0", False),
       slot("Vector4MaterialSlot", 3, "UV2", False), slot("Vector4MaterialSlot", 4, "UV3", False)]
fout = [slot("Vector3MaterialSlot", 10, "BaseColor", True), slot("Vector1MaterialSlot", 11, "Smoothness", True),
        slot("Vector1MaterialSlot", 12, "Metallic", True)]
ff = node("CustomFunctionNode", "RunoutMarkingSurface (Custom Function)", -700.0, 200.0, fin + fout,
          {"synonyms": ["code", "HLSL"], "m_SourceType": 0, "m_FunctionName": "RunoutMarkingSurface",
           "m_FunctionSource": HLSL_GUID, "m_FunctionSourceUsePragmas": True, "m_FunctionBody": ""})
vc = node("VertexColorNode", "Vertex Color", -1000.0, 200.0, [slot("Vector4MaterialSlot", 0, "Out", True)], {}, ver=0)
edge(vc, 0, ff, 1)
edge(uvnode(0, -1000.0, 300.0), 0, ff, 2)
edge(uvnode(2, -1000.0, 390.0), 0, ff, 3)
edge(uvnode(3, -1000.0, 480.0), 0, ff, 4)
edge(ff, 10, bid["SurfaceDescription.BaseColor"], 0)
edge(ff, 11, bid["SurfaceDescription.Smoothness"], 0)
edge(ff, 12, bid["SurfaceDescription.Metallic"], 0)

res = os.path.join(OUT_DIR, "Resources")
os.makedirs(res, exist_ok=True)
out = os.path.join(res, "RunoutMarking.shadergraph")
with open(out, "w", encoding="utf-8", newline="\n") as f:
    f.write("\n\n".join(json.dumps(o, indent=4) for o in objs) + "\n")
with open(out + ".meta", "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nScriptedImporter:\n  internalIDToNameTable: []\n  externalObjects: {}\n"
            "  serializedVersion: 2\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n"
            "  script: {fileID: 11500000, guid: 625f186215c104763be7675aa2d941aa, type: 3}\n" % GRAPH_GUID)
with open(os.path.join(OUT_DIR, "RunoutMarking.hlsl.meta"), "w", newline="\n") as f:
    f.write("fileFormatVersion: 2\nguid: %s\nShaderIncludeImporter:\n  externalObjects: {}\n  userData: \n"
            "  assetBundleName: \n  assetBundleVariant: \n" % HLSL_GUID)
print("wrote", out, "from", src[0], "-", len(objs), "objects")
