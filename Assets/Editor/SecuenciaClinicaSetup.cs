using System.Collections.Generic;
using System.Linq;
using Oculus.Interaction;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Crea en el Escenario 2 (Escena_nueva) el panel de la secuencia clínica (parte de Ximena):
/// título, texto, 5 filas [botón táctil | texto | √/X] y un botón CONTINUAR.
/// Los botones son copias de un botón de la tablet (se presionan con el dedo).
/// Se puede ejecutar varias veces: rehace el panel.
/// Menú: Herramientas > Escenario 2 > Armar paneles de la secuencia clínica
/// </summary>
public static class SecuenciaClinicaSetup
{
    const string ScenePath = "Assets/Scenes/Escena_nueva.unity";
    const string PanelName = "Panel_SecuenciaClinica";
    const string CtrlName = "SecuenciaClinica";
    // Panel de 0,72 × 0,66 m (1 unidad de UI = 1 mm)
    const float W = 720f, H = 660f;
    const float AltoFila = 80f;
    const float YPrimeraFila = H / 2f - 215f;

    [MenuItem("Herramientas/Escenario 2/Armar paneles de la secuencia clínica")]
    static void Menu() { if (Apply()) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene()); }

    public static void RunBatch()
    {
        var scene = EditorSceneManager.OpenScene(ScenePath);
        bool ok = false;
        try { ok = Apply(); } catch (System.Exception e) { Debug.LogError("[SECUENCIA] " + e); }
        if (ok) EditorSceneManager.SaveScene(scene);
        Debug.Log("[SECUENCIA] Terminado ok=" + ok);
        EditorApplication.Exit(ok ? 0 : 1);
    }

    static IEnumerable<Transform> Todos() =>
        EditorSceneManager.GetActiveScene().GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true));

    static Transform Buscar(params string[] nombres) =>
        nombres.Select(n => Todos().FirstOrDefault(t => t.name == n)).FirstOrDefault(t => t);

    public static bool Apply()
    {
        if (EditorSceneManager.GetActiveScene().path != ScenePath) { Debug.LogError("[SECUENCIA] Abre primero " + ScenePath); return false; }
        var origen = Buscar("Btn_DatosPaciente", "Btn_FuncionesVitales", "Btn_Diagnostico");
        if (!origen) { Debug.LogError("[SECUENCIA] No encuentro un botón táctil de la tablet para copiar"); return false; }

        foreach (var s in Object.FindObjectsOfType<SecuenciaClinicaEscenario2>(true)) Object.DestroyImmediate(s.gameObject);
        var viejo = Buscar(PanelName); if (viejo) Object.DestroyImmediate(viejo.gameObject);

        // Panel
        var panel = new GameObject(PanelName, typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        panel.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        panel.GetComponent<RectTransform>().sizeDelta = new Vector2(W, H);
        panel.transform.localScale = Vector3.one * 0.001f;
        var fondo = Hijo<Image>(panel.transform, "Fondo", Vector2.zero, Vector2.zero, Vector2.zero, Vector2.one);
        fondo.color = new Color(0.06f, 0.11f, 0.2f, 0.93f);
        var titulo = Texto(panel.transform, "Title", new Vector2(0, H / 2f - 45f), new Vector2(W - 40f, 70f), 34, FontStyles.Bold, TextAlignmentOptions.Center);
        var cuerpo = Texto(panel.transform, "Texto", new Vector2(0, H / 2f - 90f - 230f), new Vector2(W - 60f, 460f), 25, FontStyles.Normal, TextAlignmentOptions.TopLeft);
        cuerpo.rectTransform.pivot = new Vector2(0.5f, 1f);
        cuerpo.rectTransform.anchoredPosition = new Vector2(0, H / 2f - 90f);

        var ctrlGo = new GameObject(CtrlName);
        var ctrl = ctrlGo.AddComponent<SecuenciaClinicaEscenario2>();
        ctrl.panel = panel; ctrl.titulo = titulo; ctrl.texto = cuerpo;

        // 5 filas: [botón] [texto] [√/X]
        float xBoton = -W / 2f + 75f;
        var tamBoton = new Vector2(0.10f, 0.062f);
        for (int i = 0; i < 5; i++)
        {
            float y = YPrimeraFila - i * AltoFila;
            var btn = Boton(origen, panel.transform, titulo.transform, new Vector2(xBoton, y), tamBoton, ((char)('A' + i)).ToString(), "Btn_Fila" + (i + 1));
            ctrl.botones[i] = btn;
            ctrl.letras[i] = btn.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
            ctrl.etiquetas[i] = Texto(panel.transform, "Texto_Fila" + (i + 1), new Vector2(xBoton + 75f + 230f, y), new Vector2(460f, AltoFila - 6f), 22, FontStyles.Normal, TextAlignmentOptions.MidlineLeft);
            ctrl.marcas[i] = Texto(panel.transform, "Marca_Fila" + (i + 1), new Vector2(W / 2f - 35f, y), new Vector2(50f, AltoFila - 6f), 40, FontStyles.Bold, TextAlignmentOptions.Center);
            ctrl.etiquetas[i].text = ""; ctrl.marcas[i].text = "";
            // Toda la fila (botón + texto) se puede tocar o apuntar con el rayo
            var zona = Zona(panel.transform, "Zona_Fila" + (i + 1), new Vector2(-25f, y), new Vector2(W - 90f, AltoFila - 8f), new Color(0.13f, 0.22f, 0.36f, 1f), btn);
            UnityEventTools.AddIntPersistentListener(zona.alPresionar, ctrl.Presionar, i);
        }
        // CONTINUAR: barra ancha (0,34 × 0,09 m) con un botón táctil a la izquierda
        float yCont = -H / 2f + 52f;
        ctrl.botonContinuar = Boton(origen, panel.transform, titulo.transform, new Vector2(-120f, yCont), new Vector2(0.07f, 0.07f), "OK", "Btn_Continuar");
        var zc = Zona(panel.transform, "Zona_Continuar", new Vector2(0f, yCont), new Vector2(340f, 90f), new Color(0.16f, 0.42f, 0.28f, 1f), ctrl.botonContinuar);
        var tc = Texto(zc.transform, "Texto_Continuar", new Vector2(40f, 0f), new Vector2(220f, 80f), 30, FontStyles.Bold, TextAlignmentOptions.Center);
        tc.text = "CONTINUAR";
        UnityEventTools.AddVoidPersistentListener(zc.alPresionar, ctrl.PresionarContinuar);
        panel.SetActive(false);

        // Con la secuencia armada, los medicamentos esperan al CONTINUAR final (ya no aparecen por tiempo)
        var meds = Object.FindObjectOfType<EtapaMedicamentos>(true);
        if (meds) { meds.iniciarConReaccion = false; EditorUtility.SetDirty(meds); }
        // Botón MEDICAMENTOS: también por zona (dedo o rayo)
        if (meds && meds.panel && meds.botonMedicamentos)
        {
            var vieja = meds.panel.transform.Find("Zona_Medicamentos"); if (vieja) Object.DestroyImmediate(vieja.gameObject);
            var zm = Zona(meds.panel.transform, "Zona_Medicamentos", new Vector2(0f, -40f), new Vector2(340f, 130f), new Color(0.16f, 0.3f, 0.5f, 1f), meds.botonMedicamentos);
            UnityEventTools.AddVoidPersistentListener(zm.alPresionar, meds.PresionarMedicamentos);
            EditorUtility.SetDirty(meds.panel);
        }

        foreach (var c in new Object[] { panel, ctrlGo, ctrl }) EditorUtility.SetDirty(c);
        var b0 = Limites(ctrl.botones[0].transform);
        var bc = Limites(ctrl.botonContinuar.transform);
        Debug.Log($"[SECUENCIA] Panel creado: fila={b0.size:F3} m, CONTINUAR={bc.size:F3} m; medicamentos {(meds ? "esperan el CONTINUAR" : "NO encontrados (arma antes los medicamentos)")}.");
        return true;
    }

    static GameObject Boton(Transform origen, Transform panel, Transform refRot, Vector2 pos, Vector2 tamMax, string texto, string nombre)
    {
        var btn = Object.Instantiate(origen.gameObject);
        btn.name = nombre;
        btn.SetActive(true);
        foreach (var mb in btn.GetComponentsInChildren<MonoBehaviour>(true))
            if (mb && (mb.GetType().Name == "BuildingBlock" || mb.GetType().Name == "SubMenuToggle")) Object.DestroyImmediate(mb);
        btn.transform.SetParent(panel, false);
        var tb = btn.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
        if (tb)
        {
            var rel = Quaternion.Inverse(btn.transform.rotation) * tb.transform.rotation;
            btn.transform.rotation = refRot.rotation * Quaternion.Inverse(rel);
        }
        btn.transform.localScale = Vector3.one;
        btn.transform.localPosition = Vector3.zero;
        // Cabe en tamMax (ancho × alto en metros), midiendo solo lo que se ve
        var b = Limites(btn.transform, panel.right, panel.up);
        float k = Mathf.Min(tamMax.x / Mathf.Max(b.size.x, 1e-5f), tamMax.y / Mathf.Max(b.size.y, 1e-5f));
        btn.transform.localScale *= k;
        // Centrar lo visible en pos, 1,5 cm delante del panel
        btn.transform.localPosition = new Vector3(pos.x, pos.y, -15f);
        b = Limites(btn.transform, panel.right, panel.up);
        var objetivo = panel.TransformPoint(new Vector3(pos.x, pos.y, 0f));
        btn.transform.position += panel.right * (Vector3.Dot(objetivo, panel.right) - b.center.x) + panel.up * (Vector3.Dot(objetivo, panel.up) - b.center.y);
        foreach (var tm in btn.GetComponentsInChildren<TMP_Text>(true)) { tm.text = texto; tm.alignment = TextAlignmentOptions.Center; tm.enableAutoSizing = true; tm.fontSizeMin = 6; EditorUtility.SetDirty(tm); }
        foreach (var c in btn.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (!c) continue;
            var so = new SerializedObject(c); var it = so.GetIterator(); bool cambio = false;
            while (it.Next(true)) if (it.name == "m_Calls" && it.isArray && it.arraySize > 0) { it.arraySize = 0; cambio = true; }
            if (cambio) so.ApplyModifiedPropertiesWithoutUndo();
        }
        foreach (var pi in btn.GetComponentsInChildren<PokeInteractable>(true)) pi.enabled = true;
        return btn;
    }

    /// <summary>Caja visible (renderers + gráficos de UI) proyectada en los ejes del panel. size/center en (x=derecha, y=arriba).</summary>
    public static Bounds Limites(Transform t, Vector3? der = null, Vector3? arriba = null)
    {
        Vector3 r = der ?? Vector3.right, u = arriba ?? Vector3.up;
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
        void P(Vector3 p) { float x = Vector3.Dot(p, r), y = Vector3.Dot(p, u); x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y); }
        foreach (var rd in t.GetComponentsInChildren<Renderer>(true))
        {
            var b = rd.bounds;
            for (int i = 0; i < 8; i++) P(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
        }
        var esq = new Vector3[4];
        foreach (var g in t.GetComponentsInChildren<Graphic>(true)) { g.rectTransform.GetWorldCorners(esq); foreach (var e in esq) P(e); }
        if (x1 < x0) return new Bounds(t.position, Vector3.zero);
        return new Bounds(new Vector3((x0 + x1) / 2f, (y0 + y1) / 2f, 0f), new Vector3(x1 - x0, y1 - y0, 0f));
    }

    // Zona presionable con fondo visible; queda detrás de los botones y textos.
    static PresionFacilVR Zona(Transform padre, string nombre, Vector2 pos, Vector2 tam, Color color, GameObject siVisible)
    {
        var go = new GameObject(nombre, typeof(RectTransform));
        go.transform.SetParent(padre, false);
        go.transform.SetSiblingIndex(1);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = tam; rt.anchoredPosition = pos;
        go.AddComponent<Image>().color = color;
        var z = go.AddComponent<PresionFacilVR>();
        z.siVisible = siVisible;
        return z;
    }

    static T Hijo<T>(Transform padre, string nombre, Vector2 pos, Vector2 tam, Vector2 aMin, Vector2 aMax) where T : Component
    {
        var go = new GameObject(nombre, typeof(RectTransform));
        go.transform.SetParent(padre, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = aMin; rt.anchorMax = aMax; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        return go.AddComponent<T>();
    }

    static TextMeshProUGUI Texto(Transform padre, string nombre, Vector2 pos, Vector2 tam, float size, FontStyles estilo, TextAlignmentOptions al)
    {
        var go = new GameObject(nombre, typeof(RectTransform));
        go.transform.SetParent(padre, false);
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = tam; rt.anchoredPosition = pos;
        var t = go.AddComponent<TextMeshProUGUI>();
        t.fontSize = size; t.fontStyle = estilo; t.alignment = al; t.color = Color.white; t.enableWordWrapping = true;
        t.richText = true;
        return t;
    }
}
