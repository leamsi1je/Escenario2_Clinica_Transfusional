using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Crea en el Escenario 1 el panel grande "IR A ESCENA 2" con el botón INGRESAR
/// (copiado del panel "Datos del paciente" para mantener el mismo estilo) y el
/// controlador TransicionEscenario2.
/// Menú: Herramientas > Paciente > Crear panel IR A ESCENA 2
/// </summary>
public static class TransicionSetup
{
    const string ScenePath = "Assets/Scenes/Escenario1.unity";
    const string PanelName = "Panel_IrEscena2";
    const float AnchoPanel = 0.6f;      // m
    const float DistanciaPanel = 0.55f; // m (alcance del brazo)
    const float EscalaBoton = 1.5f;     // botón INGRESAR 1,5 veces el botón A de la tablet
    const float SeparacionBoton = 0.025f; // m entre el borde del panel y el botón

    // Tamaño real (m) de un objeto a lo largo de un eje (renderers + rectángulos de UI)
    static float Extension(Transform t, Vector3 eje)
    {
        Limites(t, eje, out float min, out float max);
        return max > min ? max - min : 0f;
    }

    static void Limites(Transform t, Vector3 eje, out float min, out float max)
    {
        float mn = float.MaxValue, mx = float.MinValue;
        var esquinas = new Vector3[4];
        void Punto(Vector3 p) { float d = Vector3.Dot(p, eje); if (d < mn) mn = d; if (d > mx) mx = d; }
        foreach (var r in t.GetComponentsInChildren<Renderer>(true))
        {
            var b = r.bounds;
            for (int i = 0; i < 8; i++)
                Punto(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
        }
        foreach (var rt in t.GetComponentsInChildren<RectTransform>(true)) { rt.GetWorldCorners(esquinas); foreach (var e in esquinas) Punto(e); }
        min = mn; max = mx;
    }

    [MenuItem("Herramientas/Paciente/Crear panel IR A ESCENA 2")]
    static void Menu() { if (Apply()) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene()); }

    public static void RunBatch()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath);
        bool ok = false;
        try { ok = Apply(); } catch (System.Exception e) { Debug.LogError("[TRANSICION] " + e); }
        if (ok) EditorSceneManager.SaveScene(scene);
        Debug.Log("[TRANSICION] Terminado ok=" + ok);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    static GameObject Root(string name) =>
        EditorSceneManager.GetActiveScene().GetRootGameObjects().FirstOrDefault(g => g.name == name);

    public static bool Apply()
    {
        var flujo = Object.FindObjectOfType<FlujoEscenario1>(true);
        if (!flujo) { Debug.LogError("[TRANSICION] Falta FlujoEscenario1 (ejecuta antes 'Aplicar flujo del PDF')"); return false; }
        var src = Root("Panel_DatosPaciente");
        if (!src) { Debug.LogError("[TRANSICION] Falta Panel_DatosPaciente"); return false; }

        // Rehacer desde cero si ya existía
        var oldPanel = Root(PanelName); if (oldPanel) Object.DestroyImmediate(oldPanel);
        foreach (var t in Object.FindObjectsOfType<TransicionEscenario2>(true)) Object.DestroyImmediate(t.gameObject);

        // 1) Panel (copia de "Datos del paciente"), un poco más grande
        var panel = Object.Instantiate(src);
        panel.name = PanelName;
        panel.transform.SetSiblingIndex(src.transform.GetSiblingIndex() + 1);
        panel.SetActive(false);
        // Al alcance de la mano (el botón se presiona con el dedo): panel de ~60 cm de ancho a 55 cm de la cabeza.
        var prt0 = panel.GetComponent<RectTransform>();
        float anchoActual = prt0 ? prt0.rect.width * panel.transform.lossyScale.x : 1f;
        if (anchoActual > 1e-4f) panel.transform.localScale *= AnchoPanel / anchoActual;
        var lazy = panel.GetComponent<LazyFollowPanel>();
        if (lazy)
        {
            var lso = new SerializedObject(lazy);
            var dp = lso.FindProperty("distanceFromHead"); if (dp != null) dp.floatValue = DistanciaPanel;
            lso.ApplyModifiedPropertiesWithoutUndo();
        }

        var textos = panel.GetComponentsInChildren<TMP_Text>(true);
        var titulo = textos.FirstOrDefault(t => t.name == "Title");
        if (titulo) titulo.text = "IR A ESCENA 2";
        var cuerpo = textos.FirstOrDefault(t => t.name == "TextDatosPaciente");
        if (cuerpo)
        {
            cuerpo.name = "TextIrEscena2";
            cuerpo.text = "Escenario 2\nReacción transfusional febril no hemolítica\n\nCuando estés listo, presiona INGRESAR.";
            cuerpo.alignment = TextAlignmentOptions.Center;
        }

        // 2) El botón de UI (VOLVER) no se puede tocar en VR: esta escena solo tiene interacción con el dedo
        //    (PokeInteractable), sin rayos. Se quita y se pone un clon del botón táctil A de la tablet.
        var cerrar = panel.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == "Cerrar_X");
        if (cerrar) Object.DestroyImmediate(cerrar.gameObject);

        var origen = flujo.opcionA ? flujo.opcionA.transform : null;
        var tablet = flujo.tablet ? flujo.tablet.transform : null;
        if (!origen || !tablet) { Debug.LogError("[TRANSICION] Falta el botón A o la tablet en FlujoEscenario1"); Object.DestroyImmediate(panel); return false; }

        var btn = Object.Instantiate(origen.gameObject);
        btn.name = "Btn_Ingresar";
        btn.SetActive(true);
        // Orientación: el texto del botón mira igual que el texto del panel (hacia el usuario). Mismo tamaño real que el botón A.
        btn.transform.SetParent(panel.transform, false);
        var textoBtn = btn.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
        var refPanel = titulo ? titulo.transform : panel.transform;
        if (textoBtn)
        {
            var tRel = Quaternion.Inverse(btn.transform.rotation) * textoBtn.transform.rotation;
            btn.transform.rotation = refPanel.rotation * Quaternion.Inverse(tRel);
        }
        else btn.transform.rotation = panel.transform.rotation;
        var ls = panel.transform.lossyScale;
        // Más grande que el botón A (más fácil de presionar) y DEBAJO del panel, para no tapar el texto.
        btn.transform.localScale = new Vector3(origen.lossyScale.x / ls.x, origen.lossyScale.y / ls.y, origen.lossyScale.z / ls.z) * EscalaBoton;
        btn.transform.localPosition = Vector3.zero;
        var prt = panel.GetComponent<RectTransform>();
        float altoBtn = Extension(btn.transform, panel.transform.up);
        float yAbajo = (prt ? prt.rect.yMin : 0f) - (altoBtn * 0.5f + SeparacionBoton) / Mathf.Max(ls.y, 1e-6f);
        float haciaUsuario = 0.015f / Mathf.Max(ls.z, 1e-6f); // 1,5 cm delante del panel
        btn.transform.localPosition = new Vector3(0f, yAbajo, -haciaUsuario);
        // El modelo del botón no está centrado en su origen: se corrige con su borde real.
        if (prt)
        {
            var esq = new Vector3[4]; prt.GetWorldCorners(esq);
            Vector3 up = panel.transform.up, der = panel.transform.right;
            float panelAbajo = esq.Min(e => Vector3.Dot(e, up));
            float panelCentroX = esq.Average(e => Vector3.Dot(e, der));
            Limites(btn.transform, up, out float bMin, out float bMax);
            Limites(btn.transform, der, out float xMin, out float xMax);
            btn.transform.position += up * (panelAbajo - SeparacionBoton - bMax) + der * (panelCentroX - (xMin + xMax) * 0.5f);
        }
        Debug.Log($"[TRANSICION] Botón INGRESAR: alto={altoBtn:F3} m, ancho={Extension(btn.transform, panel.transform.right):F3} m, debajo del panel.");

        // Texto y sin las acciones del botón A (las respuestas se registran por código, pero por si acaso)
        foreach (var tmp in btn.GetComponentsInChildren<TMP_Text>(true)) { tmp.text = "INGRESAR"; tmp.alignment = TextAlignmentOptions.Center; EditorUtility.SetDirty(tmp); }
        int eventosLimpiados = 0;
        foreach (var c in btn.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!c) continue;
            var cso = new SerializedObject(c); var it = cso.GetIterator(); bool cambio = false;
            while (it.Next(true))
                if (it.name == "m_Calls" && it.isArray && it.arraySize > 0) { eventosLimpiados += it.arraySize; it.arraySize = 0; cambio = true; }
            if (cambio) cso.ApplyModifiedPropertiesWithoutUndo();
        }
        foreach (var pi in btn.GetComponentsInChildren<Oculus.Interaction.PokeInteractable>(true)) pi.enabled = true;
        var boton = btn;

        // 3) Controlador de la transición
        var go = new GameObject("TransicionEscenario2");
        var tr = go.AddComponent<TransicionEscenario2>();
        tr.flujo = flujo;
        tr.panel = panel;
        tr.botonIngresar = boton;
        tr.distancia = DistanciaPanel;

        foreach (var c in new Object[] { panel, go, tr }) EditorUtility.SetDirty(c);
        Debug.Log($"[TRANSICION] Creado {PanelName} (título={(titulo ? "ok" : "NO")}, texto={(cuerpo ? "ok" : "NO")}, botón táctil=ok, eventos copiados limpiados={eventosLimpiados}) y TransicionEscenario2. Guarda la escena (Ctrl+S).");
        return true;
    }
}
