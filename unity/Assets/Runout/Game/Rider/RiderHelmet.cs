using UnityEngine;

namespace Runout.Game
{
    /// The rider's full-face helmet: one of the textured helmet models (Art/Models/Helmets, from Godot: the TLD SE5 and the 6D
    /// ATR-2 in black / silver, each with its own goggles + strap, logos in the textures), parented to the Humanoid's Head
    /// bone so it follows whatever our pose solver does with the head. Godot: Rider.use_helmet + HELMET_FITS.
    /// The glbs are modelled at real size with the head's centre at their origin and the front along glTF +X
    /// (glTFast flips X into Unity: the front is local -X). Fitted to the character's own head: the skinned vertices the
    /// Head bone carries (the model must be Read/Write enabled), centre a little up and forward of their box, size x their
    /// front-to-back length / `fitsHead`; `offset` / `scale` / `tilt` adjust it. Worked out on the rest pose, then
    /// parented to the Head bone, so it sits on the skull whatever the model's bone axes are. Test: HelmetTests.
    public sealed class RiderHelmet : MonoBehaviour
    {
        [Tooltip("the helmet model (a glb from Art/Models/Helmets)")] public GameObject model;
        [Tooltip("added to the fitted spot, in the character's frame (x right, y up, z forward), metres")]
        public Vector3 offset = Vector3.zero;
        [Tooltip("x the size fitted to the head (1 = the glb's real size scaled to this head)")]
        public float scale = 1f;
        [Tooltip("the head length (front to back, m) the glb fits at its own size (Godot: HELMET_REAL 0.92 on a ~19 cm head)")]
        public float fitsHead = 0.205f;
        [Tooltip("a real full-face shell's width / length (~25 / 34 cm); a model narrower than minWidth of it is widened to this")]
        public float realWidth = 0.73f;
        [Tooltip("only shells narrower than this share of their length get widened (the TLD glb is 20 x 34 cm: squeezed)")]
        public float minWidth = 0.66f;
        [Tooltip("degrees, + = nose down")] public float tilt = 0f;
        [Tooltip("hide the character's own hair / head parts that poke through (renderers whose name contains one of these)")]
        public string[] hideParts = { "hair", "Hair" };

        public Transform Instance { get; private set; }

        /// put the helmet on. character = the Humanoid (in its rest pose, before our solver turns any bone)
        public void Mount(Animator character)
        {
            if (model == null || character == null || !character.isHuman) return;
            Transform head = character.GetBoneTransform(HumanBodyBones.Head);
            if (head == null) { Debug.LogWarning("RiderHelmet: the character has no Head bone"); return; }
            if (Instance != null) Destroy(Instance.gameObject);
            var go = Instantiate(model);
            go.name = "Helmet";
            foreach (var c in go.GetComponentsInChildren<Collider>()) Destroy(c);
            Transform root = character.transform;
            // in the character's frame: the model's front (local -X) turned onto the character's forward (+Z)
            Quaternion inChar = Quaternion.Euler(tilt, 0f, 0f) * Quaternion.Euler(0f, 90f, 0f);
            // the head as modelled: the skinned vertices the Head bone carries most, in the character's frame
            Vector3 centre = head.position + root.rotation * new Vector3(0f, 0.095f, 0.02f);
            float k = 0.92f;
            if (HeadBounds(character, head, out Bounds hb))
            {
                // the skull's middle: the head's box (face + jaw included) less a little of its lower part
                centre = root.TransformPoint(hb.center + new Vector3(0f, -hb.size.y * 0.02f, hb.size.z * 0.25f));
                k = 0.96f * Mathf.Max(0.8f, hb.size.z / fitsHead);
                float tall = 0f;
                foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>())
                    if (smr.sharedMesh != null) tall = Mathf.Max(tall, smr.sharedMesh.bounds.size.y * smr.transform.lossyScale.y);
                Debug.Log($"RiderHelmet: rider {tall:F2} m tall, head {hb.size.x:F3} x {hb.size.y:F3} x {hb.size.z:F3} m, helmet x{k * scale:F2}");
            }
            go.transform.SetPositionAndRotation(centre + root.rotation * offset, root.rotation * inChar);
            // real-life width: the shell's own box (its node "helmet"), front-back = local X, across = local Z
            float wide = 1f;
            var shell = go.transform.Find("helmet");
            var mf = shell != null ? shell.GetComponentInChildren<MeshFilter>() : null;
            if (mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable)
            {
                // 1..99 % of the vertices (a few strays, e.g. the strap's end, would make the plain box far too big)
                var v = mf.sharedMesh.vertices;
                float L = Spread(v, 0), Wd = Spread(v, 2), Hh = Spread(v, 1);
                if (L > 0f && Wd / L < minWidth) wide = realWidth * L / Wd;
                Debug.Log($"RiderHelmet: shell {L * k * scale * 100f:F1} long x {Wd * k * scale * wide * 100f:F1} wide x " +
                          $"{Hh * k * scale * 100f:F1} cm (widened x{wide:F2})");
            }
            go.transform.localScale = new Vector3(1f, 1f, wide) * k * scale;
            go.transform.SetParent(head, true);
            Instance = go.transform;
            if (hideParts != null)
                foreach (var r in character.GetComponentsInChildren<Renderer>())
                    foreach (var s in hideParts)
                        if (!string.IsNullOrEmpty(s) && r.name.Contains(s)) { r.enabled = false; break; }
        }

        static float Spread(Vector3[] v, int axis)
        {
            if (v.Length < 10) return 0f;
            var a = new float[v.Length];
            for (int i = 0; i < v.Length; i++) a[i] = v[i][axis];
            System.Array.Sort(a);
            return a[(int)(a.Length * 0.99f)] - a[(int)(a.Length * 0.01f)];
        }

        /// the bounds (character root space, unscaled metres) of the skinned vertices weighted mostly to the Head bone
        static bool HeadBounds(Animator character, Transform head, out Bounds b)
        {
            b = default;
            bool any = false;
            Transform root = character.transform;
            foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                var mesh = smr.sharedMesh;
                if (mesh == null || !mesh.isReadable) continue;
                int hi = System.Array.IndexOf(smr.bones, head);
                if (hi < 0) continue;
                var baked = new Mesh();
                smr.BakeMesh(baked, true);
                var v = baked.vertices;
                var w = mesh.boneWeights;
                if (w.Length != v.Length) { Object.Destroy(baked); continue; }
                for (int i = 0; i < v.Length; i++)
                {
                    if (w[i].boneIndex0 != hi || w[i].weight0 < 0.6f) continue;
                    Vector3 p = root.InverseTransformPoint(smr.transform.TransformPoint(v[i]));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
                Object.Destroy(baked);
            }
            return any;
        }
    }
}
