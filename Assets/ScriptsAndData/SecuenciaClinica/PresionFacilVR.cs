using System.Collections.Generic;
using Oculus.Interaction.Input;
using UnityEngine;
using UnityEngine.Events;
using Hand = Oculus.Interaction.Input.Hand;
using Handedness = Oculus.Interaction.Input.Handedness;

/// <summary>
/// Hace "presionable" una zona rectangular de un panel de UI (p. ej. una fila entera: botón + texto):
///  - con la punta del dedo o el control: basta con empujar hacia el panel dentro de la zona;
///  - con rayo (láser) desde los controles (gatillo / A / X) o desde las manos (pinza).
/// Complementa a los botones táctiles (PokeInteractable): cualquiera de los dos dispara la acción.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class PresionFacilVR : MonoBehaviour
{
    [Tooltip("Solo funciona si este objeto está visible (p. ej. el botón de la fila)")]
    public GameObject siVisible;
    [Tooltip("Margen (m) alrededor de la zona")]
    public float margen = 0.01f;
    public UnityEvent alPresionar = new UnityEvent();

    static readonly List<PresionFacilVR> activos = new List<PresionFacilVR>();
    public static IReadOnlyList<PresionFacilVR> Activos => activos;

    RectTransform rt;
    readonly Dictionary<int, float> zAnterior = new Dictionary<int, float>();
    float ultimo = -10f;

    public bool Disponible => isActiveAndEnabled && (!siVisible || siVisible.activeInHierarchy);

    void Awake() => rt = (RectTransform)transform;

    UnityEngine.UI.Graphic[] graficos;
    bool? visibleAntes;
    // El fondo y el texto de la zona se ven solo cuando su botón está visible.
    void LateUpdate()
    {
        bool v = !siVisible || siVisible.activeInHierarchy;
        if (visibleAntes == v) return;
        visibleAntes = v;
        if (graficos == null) graficos = GetComponentsInChildren<UnityEngine.UI.Graphic>(true);
        foreach (var g in graficos) if (g) g.enabled = v;
    }
    void OnEnable() { activos.Add(this); zAnterior.Clear(); RayoVR.Asegurar(); }
    void OnDisable() => activos.Remove(this);

    /// <summary>Coordenadas del punto respecto a la zona: x,y en metros desde el centro; z &lt; 0 = delante (lado del usuario).</summary>
    public Vector3 Local(Vector3 mundo, out Vector2 mitad)
    {
        var r = rt.rect;
        var s = rt.lossyScale;
        mitad = new Vector2(r.width * Mathf.Abs(s.x), r.height * Mathf.Abs(s.y)) * 0.5f;
        Vector3 centro = rt.TransformPoint(r.center);
        return Quaternion.Inverse(rt.rotation) * (mundo - centro);
    }

    public bool Dentro(Vector3 mundo, float extra = 0f)
    {
        var l = Local(mundo, out var m);
        return Mathf.Abs(l.x) <= m.x + margen + extra && Mathf.Abs(l.y) <= m.y + margen + extra;
    }

    public bool Rayo(Ray ray, float largo, out float distancia, out Vector3 punto)
    {
        punto = default; distancia = 0f;
        var plano = new Plane(rt.forward, rt.TransformPoint(rt.rect.center));
        if (!plano.Raycast(ray, out distancia) || distancia > largo) return false;
        punto = ray.GetPoint(distancia);
        return Dentro(punto);
    }

    /// <summary>Empujar hacia el panel: la punta pasa de delante (&gt;1 cm) a tocar el plano, dentro de la zona.</summary>
    public bool Empuje(int idPunta, Vector3 punta)
    {
        var l = Local(punta, out var m);
        bool dentro = Mathf.Abs(l.x) <= m.x + margen && Mathf.Abs(l.y) <= m.y + margen;
        bool cruzo = zAnterior.TryGetValue(idPunta, out float zPrev) && zPrev < -0.01f && l.z >= -0.01f && l.z < 0.12f;
        zAnterior[idPunta] = dentro ? l.z : -1f; // fuera de la zona: se "rearma"
        return dentro && cruzo;
    }

    public void Presionar()
    {
        if (!Disponible || Time.unscaledTime - ultimo < 0.6f) return;
        ultimo = Time.unscaledTime;
        alPresionar.Invoke();
    }
}

/// <summary>
/// Láser y toque para todas las zonas PresionFacilVR activas. Se crea solo.
/// </summary>
public class RayoVR : MonoBehaviour
{
    static RayoVR instancia;
    public static void Asegurar()
    {
        if (instancia || !Application.isPlaying) return;
        instancia = new GameObject("RayoVR").AddComponent<RayoVR>();
    }

    const float Largo = 3f;
    readonly List<Hand> manos = new List<Hand>();
    OVRCameraRig rig;
    float ultimaBusqueda = -10f;
    readonly LineRenderer[] rayos = new LineRenderer[4];
    Transform cursor;
    Renderer cursorR;
    readonly bool[] pinzaAntes = new bool[2];

    void Awake()
    {
        var sh = Shader.Find("Sprites/Default");
        var mat = sh ? new Material(sh) : null;
        for (int i = 0; i < 4; i++)
        {
            var lr = new GameObject("Rayo_" + i).AddComponent<LineRenderer>();
            lr.transform.SetParent(transform, false);
            lr.positionCount = 2; lr.useWorldSpace = true; lr.startWidth = 0.004f; lr.endWidth = 0.002f;
            if (mat) lr.sharedMaterial = mat;
            lr.enabled = false;
            rayos[i] = lr;
        }
        var c = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(c.GetComponent<Collider>());
        c.transform.SetParent(transform, false);
        c.transform.localScale = Vector3.one * 0.016f;
        cursorR = c.GetComponent<Renderer>();
        if (mat) cursorR.sharedMaterial = new Material(mat);
        c.SetActive(false);
        cursor = c.transform;
    }

    void Buscar()
    {
        ultimaBusqueda = Time.unscaledTime;
        manos.Clear();
        var vistos = new HashSet<Handedness>();
        foreach (var h in FindObjectsOfType<Hand>()) if (h && h.isActiveAndEnabled && vistos.Add(h.Handedness)) manos.Add(h);
        rig = FindObjectOfType<OVRCameraRig>();
    }

    void Update()
    {
        bool hay = false;
        foreach (var z in PresionFacilVR.Activos) if (z.Disponible) { hay = true; break; }
        if (!hay) { Ocultar(); return; }
        if (Time.unscaledTime - ultimaBusqueda > 2f) Buscar();

        // 1) Empujar con la punta del dedo o con el control
        int id = 0;
        foreach (var h in manos)
        {
            id++;
            if (h && h.IsConnected && h.GetJointPose(HandJointId.HandIndexTip, out Pose tip)) Empujar(id, tip.position);
        }
        if (rig)
        {
            if (OVRInput.IsControllerConnected(OVRInput.Controller.LTouch) && rig.leftControllerAnchor) Empujar(10, rig.leftControllerAnchor.position);
            if (OVRInput.IsControllerConnected(OVRInput.Controller.RTouch) && rig.rightControllerAnchor) Empujar(11, rig.rightControllerAnchor.position);
        }

        // 2) Rayos
        bool cursorVisible = false;
        int i = 0;
        if (rig)
        {
            foreach (var (c, a) in new[] { (OVRInput.Controller.LTouch, rig.leftControllerAnchor), (OVRInput.Controller.RTouch, rig.rightControllerAnchor) })
            {
                var lr = rayos[i++];
                if (!a || !OVRInput.IsControllerConnected(c)) { lr.enabled = false; continue; }
                var ray = new Ray(a.position, a.forward);
                var z = Apuntado(ray, out Vector3 p);
                Dibujar(lr, ray, z, p, ref cursorVisible);
                if (z && (OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, c) || OVRInput.GetDown(OVRInput.Button.One, c))) z.Presionar();
            }
        }
        for (int m = 0; m < 2; m++)
        {
            var lr = rayos[2 + m];
            var h = m < manos.Count ? manos[m] : null;
            if (!h || !h.IsConnected || !h.GetPointerPose(out Pose pp)) { lr.enabled = false; pinzaAntes[m] = false; continue; }
            var ray = new Ray(pp.position, pp.forward);
            var z = Apuntado(ray, out Vector3 p);
            Dibujar(lr, ray, z, p, ref cursorVisible);
            bool pinza = h.GetIndexFingerIsPinching();
            if (z && pinza && !pinzaAntes[m]) z.Presionar();
            pinzaAntes[m] = pinza;
        }
        if (!cursorVisible) cursor.gameObject.SetActive(false);
    }

    void Empujar(int id, Vector3 punta)
    {
        foreach (var z in PresionFacilVR.Activos.ToArrayCopia())
            if (z.Disponible && z.Empuje(id, punta)) { z.Presionar(); return; }
    }

    static PresionFacilVR Apuntado(Ray ray, out Vector3 punto)
    {
        PresionFacilVR mejor = null; float dMin = float.MaxValue; punto = default;
        foreach (var z in PresionFacilVR.Activos)
            if (z.Disponible && z.Rayo(ray, Largo, out float d, out Vector3 p) && d < dMin) { dMin = d; mejor = z; punto = p; }
        return mejor;
    }

    void Dibujar(LineRenderer lr, Ray ray, PresionFacilVR z, Vector3 p, ref bool cursorVisible)
    {
        lr.enabled = true;
        lr.SetPosition(0, ray.origin);
        lr.SetPosition(1, z ? p : ray.GetPoint(1.2f));
        Color c = z ? new Color(0.3f, 1f, 0.4f, 0.95f) : new Color(1f, 1f, 1f, 0.35f);
        lr.startColor = c; lr.endColor = new Color(c.r, c.g, c.b, c.a * 0.4f);
        if (z) { cursorVisible = true; cursor.gameObject.SetActive(true); cursor.position = p; cursorR.material.color = c; }
    }

    void Ocultar()
    {
        foreach (var lr in rayos) if (lr) lr.enabled = false;
        if (cursor) cursor.gameObject.SetActive(false);
    }
}

static class ListaCopia
{
    public static PresionFacilVR[] ToArrayCopia(this IReadOnlyList<PresionFacilVR> l)
    {
        var a = new PresionFacilVR[l.Count];
        for (int i = 0; i < a.Length; i++) a[i] = l[i];
        return a;
    }
}
