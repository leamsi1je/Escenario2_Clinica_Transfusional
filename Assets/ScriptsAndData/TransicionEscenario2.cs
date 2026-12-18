using System.Collections;
using System.Collections.Generic;
using Oculus.Interaction;
using Oculus.Interaction.Input;
using Hand = Oculus.Interaction.Input.Hand;
using Handedness = Oculus.Interaction.Input.Handedness;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine.XR.Management;

/// <summary>
/// Paso del Escenario 1 al Escenario 2 (según el flujo del grupo):
///  - Estudiante (con visor): al registrar A/B/C aparece el panel "IR A ESCENA 2";
///    al presionar INGRESAR se carga el Escenario 2.
///  - Doctor/facilitador (PC sin visor): no hace el Escenario 1, pasa directo al Escenario 2.
/// El rol se decide igual que en FusionBootstrap: Quest = Estudiante; PC sin visor activo = Doctor.
/// </summary>
public class TransicionEscenario2 : MonoBehaviour
{
    public enum RolEnEditor { Automatico, Doctor, Estudiante }

    [Header("Referencias")]
    public FlujoEscenario1 flujo;
    [Tooltip("Panel grande \"IR A ESCENA 2\" (empieza oculto)")]
    public GameObject panel;
    [Tooltip("Botón INGRESAR: botón táctil (PokeInteractable, como los de la tablet) o Button de UI")]
    public GameObject botonIngresar;

    [Header("Escenario 2")]
    [Tooltip("Nombre de la escena del Escenario 2 (debe estar en Build Settings)")]
    public string escena2 = "Escena_nueva";
    [Tooltip("Segundos entre registrar la respuesta y mostrar el panel")]
    public float esperaTrasRespuesta = 3f;
    [Tooltip("Distancia del panel frente a la cabeza (m). Debe quedar al alcance de la mano: el botón se presiona con el dedo.")]
    public float distancia = 0.55f;

    [Header("Pruebas en el Editor")]
    [Tooltip("Automático: sin visor activo = Doctor (salta al Escenario 2), con visor = Estudiante. " +
             "Elige Estudiante para probar el Escenario 1 en el Editor sin visor.")]
    public RolEnEditor rolEnEditor = RolEnEditor.Automatico;

    [Tooltip("Tiempo máximo para esperar a que el visor (Quest Link) termine de arrancar antes de decidir el rol")]
    public float esperaMaximaVisor = 4f;

    [Header("Presionar INGRESAR (más fácil)")]
    [Tooltip("Margen (m) alrededor del botón: basta con acercar la punta del dedo o el control")]
    public float margenToque = 0.04f;
    [Tooltip("Cuánto se puede pasar el dedo por delante / por detrás del botón (m)")]
    public float profundidadDelante = 0.06f, profundidadDetras = 0.15f;
    [Tooltip("Láser desde los controles y las manos: apuntar al botón y apretar el gatillo o hacer pinza")]
    public bool usarRayo = true;
    public float largoRayo = 3f;

    bool cargando;
    Behaviour seguidor;                 // LazyFollowPanel del panel (se apaga: el panel se queda quieto para tocarlo)
    Vector3 zonaCentroLocal;            // zona del botón en coordenadas del panel (sin escala)
    Vector2 zonaTam;                    // ancho, alto (m)
    float fueraDeVistaDesde = -1f;
    readonly List<Hand> manos = new List<Hand>();
    OVRCameraRig rig;
    LineRenderer[] rayos = new LineRenderer[4];
    Transform cursor;
    bool[] pinzaAntes = new bool[2];

    // Escenas sin iluminación horneada (Lighting Data) quedan con luz ambiental negra cuando se cargan
    // desde otra escena (en el Editor y en el Quest). Se recalcula el ambiente del cielo en cada carga.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void RegistrarLuzAmbiental()
    {
        SceneManager.sceneLoaded -= RecalcularLuzAmbiental;
        SceneManager.sceneLoaded += RecalcularLuzAmbiental;
    }

    static void RecalcularLuzAmbiental(Scene escena, LoadSceneMode modo)
    {
        if (modo == LoadSceneMode.Single) DynamicGI.UpdateEnvironment();
    }

    void Awake()
    {
        if (panel) panel.SetActive(false);
    }

    IEnumerator Start()
    {
        if (flujo) flujo.AlResponder += _ => StartCoroutine(MostrarLuego());
        else Debug.LogWarning("[Transición] Falta la referencia a FlujoEscenario1", this);
        SuscribirBoton();
        OVRManager.HMDMounted += AlPonerseVisor;

        bool doctor = false;
        yield return DecidirRol(r => doctor = r);
        if (doctor)
        {
            Debug.Log("[Transición] Rol Doctor (sin visor): se omite el Escenario 1 y se carga " + escena2);
            Cargar();
        }
    }

    IInteractableView pokeView;
    void AlCambiarPoke(InteractableStateChangeArgs a) { if (a.NewState == InteractableState.Select) Ingresar(); }

    void SuscribirBoton()
    {
        if (!botonIngresar) { Debug.LogWarning("[Transición] Falta el botón INGRESAR", this); return; }
        pokeView = botonIngresar.GetComponentInChildren<PokeInteractable>(true);
        if (pokeView != null) pokeView.WhenStateChanged += AlCambiarPoke; // dedo, como los botones de la tablet
        var ui = botonIngresar.GetComponentInChildren<Button>(true);
        if (ui) ui.onClick.AddListener(Ingresar);
        if (pokeView == null && !ui) Debug.LogWarning("[Transición] El botón INGRESAR no tiene PokeInteractable ni Button", this);
    }

    void OnDestroy()
    {
        OVRManager.HMDMounted -= AlPonerseVisor;
        if (pokeView != null) pokeView.WhenStateChanged -= AlCambiarPoke;
    }

    // Quest = Estudiante. En PC: si el visor (Link) llega a mostrar imagen = Estudiante; si no hay visor = Doctor.
    // Se espera a que XR termine de arrancar: en el primer cuadro Link todavía no está listo.
    IEnumerator DecidirRol(System.Action<bool> esDoctor)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        esDoctor(false);
        yield break;
#else
#if UNITY_EDITOR
        if (rolEnEditor != RolEnEditor.Automatico) { esDoctor(rolEnEditor == RolEnEditor.Doctor); yield break; }
#endif
        float t = 0f;
        while (t < esperaMaximaVisor)
        {
            var manager = XRGeneralSettings.Instance ? XRGeneralSettings.Instance.Manager : null;
            var display = manager && manager.activeLoader ? manager.activeLoader.GetLoadedSubsystem<XRDisplaySubsystem>() : null;
            if (display != null && display.running) { esDoctor(false); yield break; }
            // XR ya intentó arrancar y no hay visor: no hace falta seguir esperando.
            if (manager && manager.isInitializationComplete && !manager.activeLoader) break;
            t += Time.unscaledDeltaTime;
            yield return null;
        }
        esDoctor(true);
#endif
    }

    IEnumerator MostrarLuego()
    {
        yield return new WaitForSecondsRealtime(esperaTrasRespuesta);
        MostrarPanel();
    }

    /// <summary>Muestra el panel "IR A ESCENA 2" frente al usuario.</summary>
    public void MostrarPanel()
    {
        if (!panel || cargando) return;
        // El panel se queda quieto: si sigue a la cabeza, se aleja al inclinarse para tocarlo.
        foreach (var mb in panel.GetComponents<MonoBehaviour>())
            if (mb && mb.GetType().Name == "LazyFollowPanel") { seguidor = mb; mb.enabled = false; }
        panel.SetActive(true);
        ColocarAlFrente();
        CalcularZonaBoton();
        BuscarManosYControles();
        Debug.Log($"[Transición] Panel IR A ESCENA 2 mostrado (zona del botón {zonaTam.x:0.00} x {zonaTam.y:0.00} m + margen {margenToque:0.00} m).");
    }

    // ---------- INGRESAR fácil: toque por cercanía + rayo con gatillo/pinza ----------

    void CalcularZonaBoton()
    {
        if (!botonIngresar) return;
        Transform pt = panel.transform;
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue, z = 0f; int n = 0;
        void P(Vector3 w)
        {
            Vector3 l = Quaternion.Inverse(pt.rotation) * (w - pt.position);
            x0 = Mathf.Min(x0, l.x); x1 = Mathf.Max(x1, l.x); y0 = Mathf.Min(y0, l.y); y1 = Mathf.Max(y1, l.y); z += l.z; n++;
        }
        foreach (var r in botonIngresar.GetComponentsInChildren<Renderer>(true))
        {
            var b = r.bounds;
            for (int i = 0; i < 8; i++) P(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
        }
        var esq = new Vector3[4];
        foreach (var g in botonIngresar.GetComponentsInChildren<Graphic>(true)) { g.rectTransform.GetWorldCorners(esq); foreach (var e in esq) P(e); }
        if (n == 0) { zonaCentroLocal = Quaternion.Inverse(pt.rotation) * (botonIngresar.transform.position - pt.position); zonaTam = new Vector2(0.3f, 0.12f); return; }
        zonaCentroLocal = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, z / n);
        zonaTam = new Vector2(x1 - x0, y1 - y0);
    }

    Vector3 ALocal(Vector3 w) => Quaternion.Inverse(panel.transform.rotation) * (w - panel.transform.position) - zonaCentroLocal;

    /// <summary>¿La punta del dedo / el control está sobre el botón? (zona amplia)</summary>
    public bool EnZonaBoton(Vector3 punto)
    {
        if (!panel || !panel.activeInHierarchy) return false;
        var l = ALocal(punto);
        // El panel mira hacia -Z local del usuario: "delante" = z negativo
        return Mathf.Abs(l.x) <= zonaTam.x * 0.5f + margenToque &&
               Mathf.Abs(l.y) <= zonaTam.y * 0.5f + margenToque &&
               l.z >= -profundidadDelante - 0.02f && l.z <= profundidadDetras;
    }

    /// <summary>Punto donde un rayo toca el plano del botón; true si cae sobre el botón (con margen).</summary>
    public bool RayoSobreBoton(Ray rayo, out Vector3 punto)
    {
        punto = default;
        if (!panel || !panel.activeInHierarchy) return false;
        Vector3 normal = panel.transform.forward;
        Vector3 centro = panel.transform.position + panel.transform.rotation * zonaCentroLocal;
        var plano = new Plane(normal, centro);
        if (!plano.Raycast(rayo, out float d) || d > largoRayo) return false;
        punto = rayo.GetPoint(d);
        var l = ALocal(punto);
        return Mathf.Abs(l.x) <= zonaTam.x * 0.5f + margenToque * 0.5f && Mathf.Abs(l.y) <= zonaTam.y * 0.5f + margenToque * 0.5f;
    }

    void BuscarManosYControles()
    {
        manos.Clear();
        // Una mano por lado (las que vienen del hand tracking real)
        var vistos = new HashSet<Handedness>();
        foreach (var h in FindObjectsOfType<Hand>())
            if (h && h.isActiveAndEnabled && vistos.Add(h.Handedness)) manos.Add(h);
        rig = FindObjectOfType<OVRCameraRig>();
        if (usarRayo && cursor == null) CrearRayos();
    }

    void CrearRayos()
    {
        var sh = Shader.Find("Sprites/Default");
        var mat = sh ? new Material(sh) : null;
        for (int i = 0; i < rayos.Length; i++)
        {
            var go = new GameObject("RayoIngresar_" + i);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2; lr.useWorldSpace = true;
            lr.startWidth = 0.004f; lr.endWidth = 0.002f;
            if (mat) lr.sharedMaterial = mat;
            lr.enabled = false;
            rayos[i] = lr;
        }
        var c = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(c.GetComponent<Collider>());
        c.name = "CursorIngresar";
        c.transform.SetParent(transform, false);
        c.transform.localScale = Vector3.one * 0.018f;
        if (mat) c.GetComponent<Renderer>().sharedMaterial = mat;
        c.SetActive(false);
        cursor = c.transform;
    }

    void Update()
    {
        if (cargando || !panel || !panel.activeInHierarchy) { OcultarRayos(); return; }

        // Si el estudiante se da vuelta y pierde el panel, vuelve a aparecer al frente.
        var cam = Camera.main ? Camera.main.transform : null;
        if (cam)
        {
            float ang = Vector3.Angle(Vector3.ProjectOnPlane(cam.forward, Vector3.up), Vector3.ProjectOnPlane(panel.transform.position - cam.position, Vector3.up));
            if (ang > 70f) { if (fueraDeVistaDesde < 0f) fueraDeVistaDesde = Time.unscaledTime; else if (Time.unscaledTime - fueraDeVistaDesde > 2f) { ColocarAlFrente(); fueraDeVistaDesde = -1f; } }
            else fueraDeVistaDesde = -1f;
        }

        // 1) Toque por cercanía: punta del índice o el control dentro de la zona del botón
        foreach (var h in manos)
            if (h && h.IsConnected && h.GetJointPose(HandJointId.HandIndexTip, out Pose tip) && EnZonaBoton(tip.position))
            { Debug.Log("[Transición] INGRESAR tocado con el dedo (" + h.Handedness + ")"); Ingresar(); return; }
        if (rig)
        {
            if (OVRInput.IsControllerConnected(OVRInput.Controller.LTouch) && rig.leftControllerAnchor && EnZonaBoton(rig.leftControllerAnchor.position))
            { Debug.Log("[Transición] INGRESAR tocado con el control izquierdo"); Ingresar(); return; }
            if (OVRInput.IsControllerConnected(OVRInput.Controller.RTouch) && rig.rightControllerAnchor && EnZonaBoton(rig.rightControllerAnchor.position))
            { Debug.Log("[Transición] INGRESAR tocado con el control derecho"); Ingresar(); return; }
        }

        // 2) Rayo: controles (gatillo) y manos (pinza)
        if (!usarRayo || cursor == null) return;
        bool algunoSobre = false; Vector3 puntoCursor = default; bool hayPunto = false;
        int iRayo = 0;
        if (rig)
        {
            var ctrls = new[] { (OVRInput.Controller.LTouch, rig.leftControllerAnchor), (OVRInput.Controller.RTouch, rig.rightControllerAnchor) };
            foreach (var (c, a) in ctrls)
            {
                var lr = rayos[iRayo++];
                if (!a || !OVRInput.IsControllerConnected(c)) { lr.enabled = false; continue; }
                var ray = new Ray(a.position, a.forward);
                bool sobre = RayoSobreBoton(ray, out Vector3 p);
                Dibujar(lr, ray, p, sobre);
                if (sobre) { algunoSobre = true; puntoCursor = p; hayPunto = true; }
                if (sobre && (OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger, c) || OVRInput.GetDown(OVRInput.Button.One, c)))
                { Debug.Log("[Transición] INGRESAR con rayo + gatillo (" + c + ")"); Ingresar(); return; }
            }
        }
        for (int i = 0; i < 2; i++)
        {
            var lr = rayos[2 + i];
            var h = i < manos.Count ? manos[i] : null;
            if (!h || !h.IsConnected || !h.GetPointerPose(out Pose pp)) { lr.enabled = false; pinzaAntes[i] = false; continue; }
            var ray = new Ray(pp.position, pp.forward);
            bool sobre = RayoSobreBoton(ray, out Vector3 p);
            Dibujar(lr, ray, p, sobre);
            bool pinza = h.GetIndexFingerIsPinching();
            if (sobre) { algunoSobre = true; puntoCursor = p; hayPunto = true; }
            if (sobre && pinza && !pinzaAntes[i]) { Debug.Log("[Transición] INGRESAR con rayo + pinza (" + h.Handedness + ")"); Ingresar(); return; }
            pinzaAntes[i] = pinza;
        }
        cursor.gameObject.SetActive(hayPunto);
        if (hayPunto)
        {
            cursor.position = puntoCursor;
            cursor.GetComponent<Renderer>().material.color = algunoSobre ? new Color(0.3f, 1f, 0.4f) : Color.white;
        }
    }

    void Dibujar(LineRenderer lr, Ray ray, Vector3 p, bool sobre)
    {
        lr.enabled = true;
        lr.SetPosition(0, ray.origin);
        lr.SetPosition(1, sobre ? p : ray.GetPoint(Mathf.Min(largoRayo, 1.2f)));
        Color c = sobre ? new Color(0.3f, 1f, 0.4f, 0.95f) : new Color(1f, 1f, 1f, 0.35f);
        lr.startColor = c; lr.endColor = new Color(c.r, c.g, c.b, c.a * 0.4f);
    }

    void OcultarRayos()
    {
        foreach (var lr in rayos) if (lr) lr.enabled = false;
        if (cursor) cursor.gameObject.SetActive(false);
    }

    // Tras la retroalimentación el estudiante vuelve a ponerse el visor: el panel reaparece al frente.
    void AlPonerseVisor()
    {
        if (panel && panel.activeSelf) { ColocarAlFrente(); BuscarManosYControles(); }
    }

    void ColocarAlFrente()
    {
        var cam = Camera.main ? Camera.main.transform : null;
        if (!cam) return;
        var fwd = Vector3.ProjectOnPlane(cam.forward, Vector3.up);
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(cam.up, Vector3.up);
        fwd.Normalize();
        // Un poco por debajo de los ojos: el botón queda a la altura del pecho, cómodo para el brazo.
        panel.transform.position = cam.position + fwd * distancia + Vector3.down * 0.12f;
        panel.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
    }

    public void Ingresar()
    {
        if (cargando) return;
        Debug.Log("[Transición] INGRESAR → " + escena2);
        if (botonIngresar)
            foreach (var pi in botonIngresar.GetComponentsInChildren<PokeInteractable>(true)) pi.enabled = false;
        Cargar();
    }

    void Cargar()
    {
        if (cargando) return;
        if (!Application.CanStreamedLevelBeLoaded(escena2))
        {
            Debug.LogError($"[Transición] La escena '{escena2}' no está en Build Settings.", this);
            return;
        }
        cargando = true;
        SceneManager.LoadScene(escena2, LoadSceneMode.Single);
    }
}
