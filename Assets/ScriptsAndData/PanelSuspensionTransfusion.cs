using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Oculus.Interaction;
using Oculus.Interaction.Surfaces;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Modulo independiente del Escenario 2: evaluacion y decision de suspension.
/// No modifica el monitor, las bolsas, la voz ni la escena original.
/// </summary>
[DisallowMultipleComponent]
public sealed class PanelSuspensionTransfusion : MonoBehaviour
{
    public enum Etapa { EsperandoInterrogatorio, Evaluacion, Alternativas, EsperandoCierre, Completado }

    public Etapa Estado { get; private set; } = Etapa.EsperandoInterrogatorio;
    public bool SuspensionConfirmada => Estado == Etapa.Completado;
    public UnityEvent alCompletarSuspension = new UnityEvent();

    private const string EscenaObjetivo = "Escena_nueva";
    private const float Ancho = 900f, Alto = 660f, Escala = .00085f;
    private static readonly Color Fondo = new Color32(14, 30, 42, 255);
    private static readonly Color Tarjeta = new Color32(30, 54, 68, 255);
    private static readonly Color Acento = new Color32(31, 130, 139, 255);
    private static readonly Color Blanco = new Color32(244, 249, 250, 255);
    private static readonly Color Suave = new Color32(191, 217, 221, 255);
    private static readonly Color Error = new Color32(255, 177, 169, 255);

    private MonitorTextos monitor;
    private ControladorInfusionVisual infusion;
    private DialogflowIntentClient dialogo;
    private TransfusionVoiceControl voz;
    private AudioSource audioPaciente;
    private GameObject vista;
    private TMP_Text feedback;
    private TMP_FontAsset fuente;
    private Coroutine esperaAudio;
    private Action accionPendiente;
    private readonly List<Control> controles = new List<Control>();
    private bool inicializado;

    private sealed class Control
    {
        public BoxCollider Collider;
        public Action Seleccionar;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegistrarEscenas()
    {
        SceneManager.sceneLoaded -= AlCargarEscena;
        SceneManager.sceneLoaded += AlCargarEscena;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void InstalarEscenaInicial() => InstalarSiCorresponde(SceneManager.GetActiveScene());

    private static void AlCargarEscena(Scene escena, LoadSceneMode modo) => InstalarSiCorresponde(escena);

    private static void InstalarSiCorresponde(Scene escena)
    {
        if (!escena.IsValid() || !escena.isLoaded || escena.name != EscenaObjetivo) return;
        // FusionBootstrap determina el rol en Awake. No crear interfaz en el medico.
        if (FusionBootstrap.CurrentRole != AppRole.Student) return;
        foreach (GameObject raiz in escena.GetRootGameObjects())
            if (raiz.GetComponentInChildren<PanelSuspensionTransfusion>(true) != null) return;
        var objeto = new GameObject("PanelSuspensionTransfusion");
        SceneManager.MoveGameObjectToScene(objeto, escena);
        objeto.AddComponent<PanelSuspensionTransfusion>();
    }

    private T BuscarEnEscena<T>() where T : Component
    {
        foreach (GameObject raiz in gameObject.scene.GetRootGameObjects())
        {
            var valor = raiz.GetComponentInChildren<T>(true);
            if (valor != null) return valor;
        }
        return null;
    }

    private void Start()
    {
        monitor = BuscarEnEscena<MonitorTextos>();
        infusion = BuscarEnEscena<ControladorInfusionVisual>();
        dialogo = BuscarEnEscena<DialogflowIntentClient>();
        voz = BuscarEnEscena<TransfusionVoiceControl>();
        GameObject paciente = GameObject.Find("Paciente");
        if (paciente != null) audioPaciente = paciente.GetComponent<AudioSource>();
        fuente = TMP_Settings.defaultFontAsset;
        if (fuente == null)
        {
            var texto = BuscarEnEscena<TMP_Text>();
            if (texto != null) fuente = texto.font;
        }
        if (monitor == null || infusion == null || fuente == null)
        {
            Debug.LogError("[PanelSuspension] No se encontraron monitor, infusion o fuente TMP. No se autorizara ninguna accion.", this);
            enabled = false;
            return;
        }
        if (dialogo != null) dialogo.onSubtitle.AddListener(AlResponderPaciente);
        infusion.alCompletarAccionManual.AddListener(AlCompletarAccionManual);
        inicializado = true;
        Debug.Log("[PanelSuspension] Preparado. Esperando reaccion e interrogatorio del estudiante.", this);
    }

    private void OnDestroy()
    {
        if (dialogo != null) dialogo.onSubtitle.RemoveListener(AlResponderPaciente);
        if (infusion != null) infusion.alCompletarAccionManual.RemoveListener(AlCompletarAccionManual);
    }

    private void AlResponderPaciente(string respuesta)
    {
        if (!inicializado || Estado != Etapa.EsperandoInterrogatorio || !monitor.EstadoReaccionActivo) return;
        // El Dialogflow existente resuelve la intencion y emite una respuesta fija del caso.
        // No se obliga al estudiante a pronunciar una pregunta literalmente.
        if (string.IsNullOrEmpty(respuesta) || respuesta.IndexOf("Me siento caliente", StringComparison.OrdinalIgnoreCase) < 0) return;
        if (esperaAudio == null) esperaAudio = StartCoroutine(EsperarRespuestaPaciente());
    }

    private IEnumerator EsperarRespuestaPaciente()
    {
        yield return new WaitForSecondsRealtime(.35f);
        float fin = Time.realtimeSinceStartup + 15f;
        while (audioPaciente != null && audioPaciente.isPlaying && Time.realtimeSinceStartup < fin) yield return null;
        esperaAudio = null;
        // El interrogatorio sigue abierto hasta que el estudiante elige CONTINUAR.
        // Esto permite realizar las preguntas dirigidas adicionales del documento.
        MostrarEvaluacionClinica();
    }

    /// <summary>Entrada publica para el futuro coordinador de voz o de secuencia.</summary>
    public void MostrarEvaluacionClinica()
    {
        if (!inicializado || Estado != Etapa.EsperandoInterrogatorio || !monitor.EstadoReaccionActivo) return;
        if (!CrearVista("EvaluacionClinica")) return;
        Estado = Etapa.Evaluacion;
        Encabezado("Evaluación clínica", "Revisa los hallazgos del paciente antes de continuar.");
        var cultura = CultureInfo.GetCultureInfo("es-PE");
        Texto("Funciones vitales", 45, 156, 810, 43, 34, Blanco, FontStyles.Bold);
        Texto("PA   " + monitor.SistolicaActual + "/" + monitor.DiastolicaActual + " mmHg", 45, 215, 405, 52, 36, Blanco);
        Texto("FC   " + monitor.BPMActual + " lpm", 465, 215, 390, 52, 36, Blanco);
        Texto("FR   " + monitor.RespiracionActual + " rpm", 45, 272, 405, 52, 36, Blanco);
        Texto("SpO₂   " + monitor.OxigenoActual + " %", 465, 272, 390, 52, 36, Blanco);
        Texto("Temperatura   " + monitor.TemperaturaActual.ToString("F1", cultura) + " °C", 45, 329, 810, 52, 36, Blanco);
        Texto("Examen físico", 45, 408, 810, 42, 34, Blanco, FontStyles.Bold);
        Texto("Piel caliente.", 45, 457, 810, 53, 36, Blanco);
        Boton("CONTINUAR", 45, 550, 810, 76, Acento, MostrarAlternativas);
        ActivarVista();
    }

    private void MostrarAlternativas()
    {
        if (Estado != Etapa.Evaluacion || !monitor.EstadoReaccionActivo) return;
        if (!CrearVista("AlternativasSuspension")) return;
        Estado = Etapa.Alternativas;
        if (voz != null) voz.FinalizarInterrogatorio();
        Encabezado("Suspensión de la transfusión", "Selecciona una alternativa.");
        Boton("A. Continuar la transfusión y observar.", 45, 156, 810, 78, Tarjeta, () => Elegir(0));
        Boton("B. Disminuir la velocidad de transfusión.", 45, 246, 810, 78, Tarjeta, () => Elegir(1));
        Boton("C. Suspender inmediatamente la transfusión.", 45, 336, 810, 78, Tarjeta, () => Elegir(2));
        Boton("D. Administrar antibióticos.", 45, 426, 810, 78, Tarjeta, () => Elegir(3));
        feedback = Texto("", 45, 535, 810, 91, 31, Error, FontStyles.Bold);
        ActivarVista();
    }

    private void Elegir(int indice)
    {
        if (Estado != Etapa.Alternativas || !monitor.EstadoReaccionActivo) return;
        Debug.Log("[PanelSuspension] Alternativa elegida: " + (char)('A' + indice), this);
        if (indice != 2)
        {
            if (feedback != null) feedback.text = "X  Respuesta incorrecta. Vuelve a intentarlo.";
            return; // No se altera ninguna infusion ni se habilita otra etapa.
        }
        if (!infusion.SangreFluyendo)
        {
            if (feedback != null) feedback.text = "No se detectó flujo sanguíneo inicial. Revisa la simulación.";
            return;
        }
        infusion.SuspenderSangreValidada();
        if (infusion.AccionManualPendiente != RegistroAccionesManuales.CerrarSangre)
        {
            if (feedback != null) feedback.text = "No se pudo autorizar el cierre. Inténtalo de nuevo.";
            return;
        }
        // El propio controlador de infusion muestra las instrucciones y autoriza
        // solamente el movimiento fisico del regulador. No simularlo desde la UI.
        Estado = Etapa.EsperandoCierre;
        OcultarVista();
        Debug.Log("[PanelSuspension] C validada. Esperando el cierre fisico de sangre.", this);
    }

    private void AlCompletarAccionManual(string id)
    {
        if (Estado != Etapa.EsperandoCierre || id != RegistroAccionesManuales.CerrarSangre) return;
        if (infusion.SangreFluyendo || infusion.Estado == null || infusion.Estado.Actual != EstadoInfusion.Fase.SangreSuspendida) return;
        Estado = Etapa.Completado;
        Debug.Log("[PanelSuspension] Cierre fisico confirmado. Disponible para el siguiente panel.", this);
        // Punto de integracion con la futura secuencia de cinco acciones.
        alCompletarSuspension.Invoke();
        // No iniciar NaCl automaticamente ni recuperar al paciente aqui.
    }

    private void Update()
    {
        if (!inicializado) return;
        if (Estado != Etapa.EsperandoInterrogatorio && Estado != Etapa.Completado && !monitor.EstadoReaccionActivo)
        {
            OcultarVista();
            Estado = Etapa.EsperandoInterrogatorio;
        }
#if UNITY_EDITOR
        // Solo en el Editor: prueba de panel sin tener que usar STT/Quest.
        var teclado = Keyboard.current;
        if (teclado != null)
        {
            if (teclado.f8Key.wasPressedThisFrame) MostrarEvaluacionClinica();
            if (Estado == Etapa.Evaluacion && teclado.enterKey.wasPressedThisFrame) Encolar(MostrarAlternativas);
            if (Estado == Etapa.Alternativas)
            {
                if (teclado.digit1Key.wasPressedThisFrame) Encolar(() => Elegir(0));
                else if (teclado.digit2Key.wasPressedThisFrame) Encolar(() => Elegir(1));
                else if (teclado.digit3Key.wasPressedThisFrame) Encolar(() => Elegir(2));
                else if (teclado.digit4Key.wasPressedThisFrame) Encolar(() => Elegir(3));
            }
        }
        if (vista != null && Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            Camera camara = CamaraEstudiante();
            if (camara != null) SeleccionarDesdeRayo(camara.ScreenPointToRay(Mouse.current.position.ReadValue()));
        }
#endif
        Action siguiente = accionPendiente;
        accionPendiente = null;
        siguiente?.Invoke();
    }

    private void Encolar(Action accion)
    {
        if (accionPendiente == null && vista != null) accionPendiente = accion;
    }

    private void SeleccionarDesdeRayo(Ray rayo)
    {
        Control elegido = null;
        float menor = float.MaxValue;
        foreach (Control c in controles)
            if (c.Collider != null && c.Collider.Raycast(rayo, out RaycastHit hit, 8f) && hit.distance < menor)
            { elegido = c; menor = hit.distance; }
        if (elegido != null) Encolar(elegido.Seleccionar);
    }

    private Camera CamaraEstudiante()
    {
        if (Camera.main != null && Camera.main.gameObject.scene == gameObject.scene) return Camera.main;
        foreach (Camera camara in Camera.allCameras)
            if (camara.isActiveAndEnabled && camara.targetTexture == null && camara.gameObject.scene == gameObject.scene) return camara;
        return null;
    }

    private bool CrearVista(string nombre)
    {
        Camera camara = CamaraEstudiante();
        if (vista == null && camara == null)
        {
            Debug.LogWarning("[PanelSuspension] No hay camara de estudiante activa para mostrar el panel.", this);
            return false;
        }
        Vector3 posicion;
        Quaternion rotacion;
        if (vista != null)
        {
            posicion = vista.transform.position;
            rotacion = vista.transform.rotation;
        }
        else
        {
            Vector3 delante = Vector3.ProjectOnPlane(camara.transform.forward, Vector3.up).normalized;
            if (delante.sqrMagnitude < .01f) delante = Vector3.forward;
            posicion = camara.transform.position + delante * .85f - Vector3.up * .08f;
            rotacion = Quaternion.LookRotation(delante, Vector3.up);
        }
        OcultarVista();
        vista = new GameObject(nombre, typeof(RectTransform), typeof(Canvas));
        vista.SetActive(false); // Inyectar dependencias del SDK antes de Awake/OnEnable.
        vista.transform.SetParent(transform, false);
        vista.transform.SetPositionAndRotation(posicion, rotacion);
        vista.transform.localScale = Vector3.one * Escala;
        RectTransform rect = (RectTransform)vista.transform;
        rect.sizeDelta = new Vector2(Ancho, Alto);
        Canvas canvas = vista.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = camara;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 20;
        CrearImagen("Fondo", 0, 0, Ancho, Alto, Fondo);
        CrearImagen("Barra", 0, 0, Ancho, 8, Acento);
        return true;
    }

    private void ActivarVista()
    {
        vista.SetActive(true);
        Physics.SyncTransforms();
    }

    private void OcultarVista()
    {
        if (vista != null) { vista.SetActive(false); Destroy(vista); vista = null; }
        controles.Clear();
        feedback = null;
        accionPendiente = null;
    }

    private void Encabezado(string titulo, string subtitulo)
    {
        Texto(titulo, 45, 27, 810, 65, 45, Blanco, FontStyles.Bold);
        Texto(subtitulo, 45, 100, 810, 45, 27, Suave);
    }

    private RectTransform Rect(string nombre, Transform padre, float x, float y, float w, float h)
    {
        var objeto = new GameObject(nombre, typeof(RectTransform));
        var rect = (RectTransform)objeto.transform;
        rect.SetParent(padre, false);
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(w, h);
        return rect;
    }

    private Image CrearImagen(string nombre, float x, float y, float w, float h, Color color)
    {
        RectTransform rect = Rect(nombre, vista.transform, x, y, w, h);
        Image imagen = rect.gameObject.AddComponent<Image>();
        imagen.color = color;
        imagen.raycastTarget = false;
        return imagen;
    }

    private TMP_Text Texto(string contenido, float x, float y, float w, float h, float tamano, Color color,
        FontStyles estilo = FontStyles.Normal, Transform padre = null, TextAlignmentOptions alineacion = TextAlignmentOptions.TopLeft)
    {
        RectTransform rect = Rect("Texto", padre != null ? padre : vista.transform, x, y, w, h);
        var texto = rect.gameObject.AddComponent<TextMeshProUGUI>();
        texto.font = fuente;
        texto.text = contenido;
        texto.fontSize = tamano;
        texto.fontStyle = estilo;
        texto.color = color;
        texto.alignment = alineacion;
        texto.enableWordWrapping = true;
        texto.raycastTarget = false;
        return texto;
    }

    private void Boton(string etiqueta, float x, float y, float w, float h, Color color, Action accion)
    {
        Image imagen = CrearImagen("Boton_" + etiqueta, x, y, w, h, color);
        Texto(etiqueta, 22, 0, w - 44, h, 35, Blanco, FontStyles.Bold, imagen.transform, TextAlignmentOptions.MidlineLeft);

        // La superficie es del mismo tipo empleado por los botones de la tablet:
        // PokeInteractable, PlaneSurface y ClippedPlaneSurface (Meta Interaction SDK).
        var superficie = new GameObject("Superficie tactil");
        superficie.transform.SetParent(imagen.transform, false);
        superficie.transform.localPosition = new Vector3(w * .5f, -h * .5f, -3f);
        var plano = superficie.AddComponent<PlaneSurface>();
        plano.InjectAllPlaneSurface(PlaneSurface.NormalFacing.Backward, false);
        var recorte = superficie.AddComponent<BoundsClipper>();
        recorte.Position = Vector3.zero;
        recorte.Size = new Vector3(w, h, 6f);
        var parche = superficie.AddComponent<ClippedPlaneSurface>();
        parche.InjectAllClippedPlaneSurface(plano, new IBoundsClipper[] { recorte });
        var tactil = superficie.AddComponent<PokeInteractable>();
        tactil.InjectAllPokeInteractable(parche);
        tactil.WhenPointerEventRaised += evento =>
        {
            if (evento.Type == PointerEventType.Select) Encolar(accion);
        };
        var collider = superficie.AddComponent<BoxCollider>();
        collider.size = new Vector3(w, h, 6f);
        collider.isTrigger = true;
        controles.Add(new Control { Collider = collider, Seleccionar = accion });
    }
}
