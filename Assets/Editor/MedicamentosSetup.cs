using System.Collections.Generic;
using System.Linq;
using Oculus.Interaction;
using Oculus.Interaction.HandGrab;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Arma en el Escenario 2 (Escena_nueva) la etapa de medicamentos del flujo:
///  - 4 medicamentos (Paracetamol, Furosemida, Adrenalina, Hidrocortisona) dentro del 2.º cajón,
///    agarrables con la mano y con los controles, con su nombre visible.
///  - Panel con el botón MEDICAMENTOS (táctil, copia de un botón de la tablet) e instrucciones.
///  - EtapaMedicamentos: detección en la bolsa de NaCl, alarma y recuperación.
/// Se puede ejecutar varias veces: rehace el panel y vuelve a acomodar los frascos.
/// Menú: Herramientas > Escenario 2 > Armar etapa de medicamentos
/// </summary>
public static class MedicamentosSetup
{
    const string ScenePath = "Assets/Scenes/Escena_nueva.unity";
    const string PanelName = "Panel_Medicamentos";
    const string EtapaName = "EtapaMedicamentos";
    const float AltoFrasco = 0.10f;   // m, tamaño real aproximado de un frasco/ampolla grande
    const float AnchoBoton = 0.26f;   // m

    // Modelo existente en la escena → MedicationID
    static readonly (string[] nombres, string id)[] Mapa =
    {
        (new[] { "Med_Paracetamol", "Paracetamol" }, "Paracetamol"),
        (new[] { "Med_Furosemida", "Paracetamol_duo_frasco" }, "Furosemida"),
        (new[] { "Med_Adrenalina", "Paracetamol_frasco_rojo" }, "Adrenalina"),
        (new[] { "Med_Hidrocortisona", "Paracetamol_frasco_verde" }, "Hidrocortisona"),
    };

    [MenuItem("Herramientas/Escenario 2/Armar etapa de medicamentos")]
    static void Menu() { if (Apply()) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene()); }

    public static void RunBatch()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath);
        bool ok = false;
        try { ok = Apply(); } catch (System.Exception e) { Debug.LogError("[MEDS] " + e); }
        if (ok) EditorSceneManager.SaveScene(scene);
        Debug.Log("[MEDS] Terminado ok=" + ok);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    static IEnumerable<Transform> Todos() =>
        EditorSceneManager.GetActiveScene().GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true));

    static Transform Buscar(params string[] nombres) =>
        nombres.Select(n => Todos().FirstOrDefault(t => t.name == n)).FirstOrDefault(t => t);

    static Bounds BoundsMundo(Transform t)
    {
        var rs = t.GetComponentsInChildren<Renderer>(true).Where(r => !(r is ParticleSystemRenderer)).ToArray();
        if (rs.Length == 0) return new Bounds(t.position, Vector3.zero);
        var b = rs[0].bounds; foreach (var r in rs.Skip(1)) b.Encapsulate(r.bounds);
        return b;
    }

    public static bool Apply()
    {
        if (EditorSceneManager.GetActiveScene().path != ScenePath)
        { Debug.LogError("[MEDS] Abre primero " + ScenePath); return false; }

        var cajon = Buscar("cajon2");
        if (!cajon) { Debug.LogError("[MEDS] No encuentro cajon2 en el coche de paro"); return false; }
        var bc = BoundsMundo(cajon);
        Debug.Log($"[MEDS] cajon2 bounds centro={bc.center:F3} tamaño={bc.size:F3}");

        // Rehacer desde cero lo creado antes por este script
        foreach (var e in Object.FindObjectsOfType<EtapaMedicamentos>(true)) Object.DestroyImmediate(e.gameObject);
        var viejo = Buscar(PanelName); if (viejo) Object.DestroyImmediate(viejo.gameObject);

        var etapaGo = new GameObject(EtapaName);
        var etapa = etapaGo.AddComponent<EtapaMedicamentos>();

        // ---------- 1) Medicamentos ----------
        // Fila a lo largo del lado más largo del cajón
        bool alongX = bc.size.x >= bc.size.z;
        float largo = (alongX ? bc.size.x : bc.size.z) * 0.8f;
        var meds = new List<MedicamentoAdministrable>();
        for (int i = 0; i < Mapa.Length; i++)
        {
            var t = Buscar(Mapa[i].nombres);
            if (!t) { Debug.LogError("[MEDS] No encuentro el modelo de " + Mapa[i].id); Object.DestroyImmediate(etapaGo); return false; }
            var go = t.gameObject;
            go.name = "Med_" + Mapa[i].id;
            go.SetActive(true);

            // Al cajón 2, tamaño real y en fila sobre el fondo del cajón
            t.SetParent(cajon, true);
            var b = BoundsMundo(t);
            float mayor = Mathf.Max(b.size.x, b.size.y, b.size.z);
            if (mayor > 1e-5f) t.localScale *= AltoFrasco / mayor;
            b = BoundsMundo(t);
            float k = (i + 0.5f) / Mapa.Length - 0.5f;
            var destino = new Vector3(
                alongX ? bc.center.x + k * largo : bc.center.x,
                bc.min.y + 0.012f + b.extents.y,
                alongX ? bc.center.z : bc.center.z + k * largo);
            t.position += destino - b.center;

            // Física: quieto en el cajón (no cae), sin lanzar al soltar
            var rb = Obtener<Rigidbody>(go);
            rb.isKinematic = true; rb.useGravity = false;

            // Colisionador simple (los MeshCollider cóncavos no sirven para agarrar)
            foreach (var c in go.GetComponents<Collider>()) Object.DestroyImmediate(c);
            var box = go.AddComponent<BoxCollider>();
            var mf = go.GetComponent<MeshFilter>();
            if (mf && mf.sharedMesh) { box.center = mf.sharedMesh.bounds.center; box.size = mf.sharedMesh.bounds.size; }

            var grab = Obtener<Grabbable>(go);
            grab.InjectOptionalRigidbody(rb);
            grab.InjectOptionalThrowWhenUnselected(false);
            grab.InjectOptionalKinematicWhileSelected(true);

            // Mano (hand tracking y manos de los controles) + controles
            foreach (var old in go.GetComponents<HandGrabInteractable>()) Object.DestroyImmediate(old);
            foreach (var old in go.GetComponents<GrabInteractable>()) Object.DestroyImmediate(old);
            var hgi = go.AddComponent<HandGrabInteractable>();
            hgi.InjectRigidbody(rb);
            hgi.InjectOptionalPointableElement(grab);
            var gi = go.AddComponent<GrabInteractable>();
            gi.InjectRigidbody(rb);
            gi.InjectOptionalPointableElement(grab);
            foreach (var comp in new Component[] { hgi, gi })
            {
                var so = new SerializedObject(comp);
                var p = so.FindProperty("_pointableElement"); if (p != null) p.objectReferenceValue = grab;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            var med = Obtener<MedicamentoAdministrable>(go);
            med.idMedicamento = Mapa[i].id;

            // Nombre visible (objeto aparte, sigue al frasco)
            var etiquetaGo = new GameObject("Etiqueta_" + Mapa[i].id);
            etiquetaGo.transform.SetParent(etapaGo.transform, false);
            var tmp = etiquetaGo.AddComponent<TextMeshPro>();
            tmp.text = Mapa[i].id.ToUpperInvariant();
            tmp.fontSize = 0.22f;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.enableWordWrapping = false;
            tmp.color = new Color(1f, 0.95f, 0.6f);
            tmp.rectTransform.sizeDelta = new Vector2(0.3f, 0.05f);
            tmp.transform.position = BoundsMundo(t).center + Vector3.up * (AltoFrasco * 0.5f + 0.025f);
            etiquetaGo.SetActive(false);
            med.etiqueta = tmp;

            foreach (var c in new Object[] { go, t, rb, box, grab, hgi, gi, med, tmp }) EditorUtility.SetDirty(c);
            meds.Add(med);
            Debug.Log($"[MEDS] {Mapa[i].id}: en cajon2, centro={BoundsMundo(t).center:F3}, tamaño={BoundsMundo(t).size:F3}");
        }

        // ---------- 2) Panel ----------
        var panel = new GameObject(PanelName, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = panel.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace;
        var prt = panel.GetComponent<RectTransform>();
        prt.sizeDelta = new Vector2(640, 400);
        panel.transform.localScale = Vector3.one * 0.001f;       // 0,64 × 0,40 m
        var fondo = Hijo<Image>(panel.transform, "Fondo", Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        fondo.color = new Color(0.06f, 0.11f, 0.2f, 0.92f);
        var titulo = Hijo<TextMeshProUGUI>(panel.transform, "Title", new Vector2(0, 1), new Vector2(1, 1), new Vector2(20, -80), new Vector2(-20, -15));
        titulo.text = "TRATAMIENTO FARMACOLÓGICO"; titulo.fontSize = 34; titulo.fontStyle = FontStyles.Bold;
        titulo.alignment = TextAlignmentOptions.Center; titulo.color = Color.white;
        var cuerpo = Hijo<TextMeshProUGUI>(panel.transform, "Texto", new Vector2(0, 0), new Vector2(1, 1), new Vector2(30, 30), new Vector2(-30, -90));
        cuerpo.text = ""; cuerpo.fontSize = 25; cuerpo.alignment = TextAlignmentOptions.TopLeft; cuerpo.color = Color.white;
        cuerpo.enableWordWrapping = true;

        // Botón táctil MEDICAMENTOS: copia de un botón de la tablet (se presiona con el dedo)
        var origen = Buscar("Btn_DatosPaciente", "Btn_FuncionesVitales", "Btn_Diagnostico");
        if (!origen) { Debug.LogError("[MEDS] No encuentro un botón táctil de la tablet para copiar"); return false; }
        var btn = Object.Instantiate(origen.gameObject);
        btn.name = "Btn_Medicamentos";
        btn.SetActive(true);
        foreach (var mb in btn.GetComponentsInChildren<MonoBehaviour>(true))
            if (mb && (mb.GetType().Name == "BuildingBlock" || mb.GetType().Name == "SubMenuToggle")) Object.DestroyImmediate(mb);
        btn.transform.SetParent(panel.transform, false);
        var textoBtn = btn.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
        if (textoBtn)
        {
            var rel = Quaternion.Inverse(btn.transform.rotation) * textoBtn.transform.rotation;
            btn.transform.rotation = titulo.transform.rotation * Quaternion.Inverse(rel);
        }
        else btn.transform.rotation = panel.transform.rotation;
        btn.transform.localScale = Vector3.one;
        btn.transform.localPosition = Vector3.zero;
        float anchoBtn = AnchoMundo(btn.transform, panel.transform.right);
        if (anchoBtn > 1e-5f) btn.transform.localScale *= AnchoBoton / anchoBtn;
        btn.transform.localPosition = new Vector3(0f, -40f, -15f);   // centro-abajo, 1,5 cm delante del panel
        foreach (var tm in btn.GetComponentsInChildren<TMP_Text>(true)) { tm.text = "MEDICAMENTOS"; tm.alignment = TextAlignmentOptions.Center; EditorUtility.SetDirty(tm); }
        int limpiados = LimpiarEventos(btn);
        foreach (var pi in btn.GetComponentsInChildren<PokeInteractable>(true)) pi.enabled = true;
        bool surfaceInterna = btn.GetComponentsInChildren<PokeInteractable>(true).All(pi =>
        {
            var so = new SerializedObject(pi); var s = so.FindProperty("_surfacePatch");
            var o = s?.objectReferenceValue as Component;
            return o == null || o.transform.IsChildOf(btn.transform);
        });
        panel.SetActive(false);

        // ---------- 3) Controlador ----------
        etapa.panel = panel;
        etapa.botonMedicamentos = btn;
        etapa.tituloPanel = titulo;
        etapa.textoPanel = cuerpo;
        etapa.medicamentos = meds.ToArray();
        foreach (var c in new Object[] { panel, etapaGo, etapa, btn }) EditorUtility.SetDirty(c);
        Debug.Log($"[MEDS] Panel creado (botón táctil ancho={AnchoMundo(btn.transform, panel.transform.right):F3} m, eventos copiados limpiados={limpiados}, superficie interna={surfaceInterna}). Etapa con {meds.Count} medicamentos.");
        return true;
    }

    // (No usar ?? con componentes de Unity: en el Editor GetComponent devuelve un "null falso".)
    static T Obtener<T>(GameObject go) where T : Component
    {
        var c = go.GetComponent<T>();
        return c ? c : go.AddComponent<T>();
    }

    static T Hijo<T>(Transform padre, string nombre, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax) where T : Component
    {
        var go = new GameObject(nombre, typeof(RectTransform));
        go.transform.SetParent(padre, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = aMin; rt.anchorMax = aMax; rt.offsetMin = oMin; rt.offsetMax = oMax;
        return go.AddComponent<T>();
    }

    static float AnchoMundo(Transform t, Vector3 eje)
    {
        float min = float.MaxValue, max = float.MinValue;
        var esquinas = new Vector3[4];
        void Punto(Vector3 p) { float d = Vector3.Dot(p, eje); min = Mathf.Min(min, d); max = Mathf.Max(max, d); }
        foreach (var r in t.GetComponentsInChildren<Renderer>(true))
        { var b = r.bounds; Punto(b.min); Punto(b.max); }
        foreach (var rt in t.GetComponentsInChildren<RectTransform>(true))
        { rt.GetWorldCorners(esquinas); foreach (var e in esquinas) Punto(e); }
        return max > min ? max - min : 0f;
    }

    static int LimpiarEventos(GameObject go)
    {
        int n = 0;
        foreach (var c in go.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!c) continue;
            var so = new SerializedObject(c); var it = so.GetIterator(); bool cambio = false;
            while (it.Next(true))
                if (it.name == "m_Calls" && it.isArray && it.arraySize > 0) { n += it.arraySize; it.arraySize = 0; cambio = true; }
            if (cambio) so.ApplyModifiedPropertiesWithoutUndo();
        }
        return n;
    }
}
