using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Modulo del Escenario 2: evaluacion, suspension y manejo inicial con NaCl.
/// No modifica el monitor, las bolsas, la voz ni la escena original.
/// </summary>
[DisallowMultipleComponent]
public sealed class PanelSuspensionTransfusion : MonoBehaviour
{
    public enum Etapa { EsperandoInterrogatorio, Evaluacion, Alternativas, EsperandoCierre, Manejo, EsperandoNaCl, ManejoListo, Completado }

    public Etapa Estado { get; private set; } = Etapa.EsperandoInterrogatorio;
    public bool SuspensionConfirmada { get; private set; }
    public bool NaClConfirmado => secuencia.Paso > 0;
    public UnityEvent alCompletarSuspension = new UnityEvent();
    // El receptor de esta señal podrá abrir la etapa de medicamentos cuando se integre.
    public UnityEvent alCompletarManejo = new UnityEvent();
    public UnityEvent<string> alValidarSeleccionManejo = new UnityEvent<string>();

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
    private readonly List<Mano> manos = new List<Mano>();
    private readonly SecuenciaManejoTransfusion secuencia = new SecuenciaManejoTransfusion();
    private bool inicializado;
    private bool mostrarManejoPendiente;
    // El orden de presentación es diferente al orden interno del caso académico.
    private static readonly int[] OrdenVisual = { 2, 4, 0, 1, 3 };
    private static readonly string[] AccionesManejo = {
        "Mantener la vía venosa permeable con solución salina 0,9 %.",
        "Verificar la identificación del paciente y de la unidad transfundida.",
        "Monitorizar signos vitales.",
        "Notificar al médico responsable.",
        "Comunicar el evento al Banco de Sangre."
    };

    private sealed class Control
    {
        public BoxCollider Collider;
        public Action Seleccionar;
        public Image Imagen;
        public Color ColorBase;
    }

    private sealed class Mano
    {
        public OVRHand Seguimiento;
        public OVRSkeleton Esqueleto;
        public readonly PinzaDeliberada<Control> Pinza = new PinzaDeliberada<Control>();
        public Control Objetivo;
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
        // Estos dos componentes de OVRHand ya pertenecen a las manos del estudiante.
        foreach (GameObject raiz in gameObject.scene.GetRootGameObjects())
            foreach (OVRHand mano in raiz.GetComponentsInChildren<OVRHand>(true))
                manos.Add(new Mano { Seguimiento = mano, Esqueleto = mano.GetComponent<OVRSkeleton>() });
        if (manos.Count == 0)
            Debug.LogWarning("[PanelSuspension] No se encontraron manos OVR. La prueba del editor sigue disponible.", this);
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
        Encabezado("Evaluación clínica", "Revisa los hallazgos. Apunta y haz pinza para continuar.");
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
        Encabezado("Suspensión de la transfusión", "Apunta a una alternativa y mantén una pinza breve.");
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
        if (Estado == Etapa.EsperandoCierre && id == RegistroAccionesManuales.CerrarSangre)
        {
            if (infusion.SangreFluyendo || infusion.Estado == null ||
                infusion.Estado.Actual != EstadoInfusion.Fase.SangreSuspendida) return;
            SuspensionConfirmada = true;
            secuencia.Reiniciar();
            Estado = Etapa.Manejo;
            mostrarManejoPendiente = true;
            Debug.Log("[PanelSuspension] Cierre fisico confirmado. Habilitando panel de manejo.", this);
            alCompletarSuspension.Invoke();
            return;
        }
        if (Estado != Etapa.EsperandoNaCl || id != RegistroAccionesManuales.AbrirNaCl) return;
        if (infusion.Estado == null || !infusion.NaClFluyendo || infusion.SangreFluyendo ||
            infusion.Estado.Actual != EstadoInfusion.Fase.NaClActivo) return;
        if (!secuencia.ConfirmarNaCl()) return;
        Estado = Etapa.Manejo;
        mostrarManejoPendiente = true;
        Debug.Log("[PanelManejo] Apertura fisica NaCl confirmada.", this);
        alValidarSeleccionManejo.Invoke(AccionesManejo[0]);
    }

    private void MostrarManejo()
    {
        if (!SuspensionConfirmada || Estado != Etapa.Manejo || !monitor.EstadoReaccionActivo) return;
        if (!CrearVista("AccionesClinicas")) return;
        mostrarManejoPendiente = false;
        Encabezado("Manejo inicial de la reacción", "Selecciona una acción cada vez. Confirma con pinza.");
        foreach (int indice in OrdenVisual)
        {
            int posicion = Array.IndexOf(OrdenVisual, indice);
            bool registrada = indice < secuencia.Paso;
            string etiqueta = registrada ? "✓ " + AccionesManejo[indice] : AccionesManejo[indice];
            Boton(etiqueta, 45, 150 + posicion * 79, 810, 74,
                registrada ? Acento : Tarjeta,
                registrada ? null : (Action)(() => ElegirAccion(indice)), 31);
        }
        feedback = Texto(secuencia.Paso > 0 ? "Acciones registradas: " + secuencia.Paso + " de 5." : "",
            45, 555, 810, 70, 30, Suave, FontStyles.Bold);
        ActivarVista();
    }

    private void ElegirAccion(int indice)
    {
        if (Estado != Etapa.Manejo || !monitor.EstadoReaccionActivo || !SuspensionConfirmada) return;
        Debug.Log("[PanelManejo] Seleccion: " + AccionesManejo[indice], this);
        if (!secuencia.EsSiguiente(indice))
        {
            if (feedback != null)
            {
                feedback.color = Error;
                feedback.text = "X  Orden incorrecto. Vuelve a intentarlo.";
            }
            return;
        }
        if (indice == 0)
        {
            if (infusion.Estado == null || infusion.Estado.Actual != EstadoInfusion.Fase.SangreSuspendida)
                return;
            infusion.ActivarNaClValidado(); // Únicamente autoriza abrir el regulador, NO inicia líquido.
            if (infusion.AccionManualPendiente != RegistroAccionesManuales.AbrirNaCl)
            {
                if (feedback != null)
                {
                    feedback.color = Error;
                    feedback.text = "No se pudo autorizar NaCl. Inténtalo nuevamente.";
                }
                return;
            }
            Estado = Etapa.EsperandoNaCl;
            OcultarVista(); // Dejar libres las manos para mover el regulador.
            Debug.Log("[PanelManejo] NaCl autorizado. Esperando apertura fisica.", this);
            return;
        }
        // Las otras cuatro acciones se evalúan como decisiones académicas.
        // Nunca se emite una confirmación física ni se simula trabajo de los compañeros.
        if (!infusion.NaClFluyendo || infusion.SangreFluyendo || !secuencia.RegistrarSeleccion(indice)) return;
        alValidarSeleccionManejo.Invoke(AccionesManejo[indice]);
        Debug.Log("[PanelManejo] Seleccion registrada: " + secuencia.Paso + "/5", this);
        if (secuencia.Terminada)
        {
            Estado = Etapa.ManejoListo;
            MostrarContinuarManejo();
        }
        else
        {
            mostrarManejoPendiente = true;
            MostrarManejo();
        }
    }

    private void MostrarContinuarManejo()
    {
        if (Estado != Etapa.ManejoListo || !secuencia.Terminada) return;
        if (!CrearVista("ManejoCompletado")) return;
        Encabezado("Manejo inicial completado", "Has registrado las cinco acciones en el orden del caso.");
        Texto("NaCl: apertura física confirmada.", 45, 205, 810, 55, 36, Blanco);
        Texto("Otras cuatro acciones: selecciones registradas.", 45, 280, 810, 90, 34, Blanco);
        Boton("CONTINUAR", 45, 535, 810, 80, Acento, FinalizarManejo);
        ActivarVista();
    }

    private void FinalizarManejo()
    {
        if (Estado != Etapa.ManejoListo || !secuencia.Terminada) return;
        Estado = Etapa.Completado;
        OcultarVista();
        Debug.Log("[PanelManejo] Manejo completado. Disponible para integrar medicamentos.", this);
        alCompletarManejo.Invoke();
    }

    private void Update()
    {
        if (!inicializado) return;
        if (Estado != Etapa.EsperandoInterrogatorio && Estado != Etapa.Completado && !monitor.EstadoReaccionActivo)
        {
            OcultarVista();
            Estado = Etapa.EsperandoInterrogatorio;
            SuspensionConfirmada = false;
            secuencia.Reiniciar();
            mostrarManejoPendiente = false;
        }
        if (mostrarManejoPendiente && Estado == Etapa.Manejo) MostrarManejo();
        ActualizarPinzas();
#if UNITY_EDITOR
        // Los números sin modificadores son poses de mano del Meta XR Simulator.
        // No deben validar opciones. Ctrl+1..5 es solo una alternativa de prueba.
        var teclado = Keyboard.current;
        if (teclado != null)
        {
            if (teclado.f8Key.wasPressedThisFrame) MostrarEvaluacionClinica();
            if (Estado == Etapa.Evaluacion && teclado.enterKey.wasPressedThisFrame) Encolar(MostrarAlternativas);
            if (Estado == Etapa.ManejoListo && teclado.enterKey.wasPressedThisFrame) Encolar(FinalizarManejo);
            if ((teclado.leftCtrlKey.isPressed || teclado.rightCtrlKey.isPressed)
                && (Estado == Etapa.Alternativas || Estado == Etapa.Manejo))
            {
                int posicion = teclado.digit1Key.wasPressedThisFrame ? 0 :
                    teclado.digit2Key.wasPressedThisFrame ? 1 :
                    teclado.digit3Key.wasPressedThisFrame ? 2 :
                    teclado.digit4Key.wasPressedThisFrame ? 3 :
                    teclado.digit5Key.wasPressedThisFrame ? 4 : -1;
                if (posicion >= 0)
                {
                    if (Estado == Etapa.Alternativas && posicion < 4) Encolar(() => Elegir(posicion));
                    else if (Estado == Etapa.Manejo && posicion < OrdenVisual.Length
                        && OrdenVisual[posicion] >= secuencia.Paso)
                    {
                        int indice = OrdenVisual[posicion];
                        Encolar(() => ElegirAccion(indice));
                    }
                }
            }
        }
#endif
        Action siguiente = accionPendiente;
        accionPendiente = null;
        siguiente?.Invoke();
    }

    private void ActualizarPinzas()
    {
        if (vista == null || controles.Count == 0) return;
        Control confirmada = null;
        bool ambigua = false;
        foreach (Mano mano in manos)
        {
            bool valida = mano.Seguimiento != null && mano.Seguimiento.isActiveAndEnabled &&
                mano.Seguimiento.IsTracked && mano.Seguimiento.IsDataValid;
            mano.Objetivo = valida ? ObjetivoDeMano(mano) : null;
            bool pinch = valida && mano.Seguimiento.GetFingerIsPinching(OVRHand.HandFinger.Index);
            Control resultado = mano.Pinza.Actualizar(valida, pinch, mano.Objetivo, Time.unscaledTime);
            if (resultado != null)
            {
                if (confirmada != null && confirmada != resultado) ambigua = true;
                confirmada = resultado;
            }
        }
        foreach (Control control in controles)
        {
            bool apuntado = false;
            foreach (Mano mano in manos)
                if (mano.Objetivo == control) { apuntado = true; break; }
            control.Imagen.color = apuntado ? Color.Lerp(control.ColorBase, Blanco, .19f) : control.ColorBase;
        }
        if (confirmada == null) return;
        // El simulador puede cerrar ambas manos a la vez. Nunca decidir
        // arbitrariamente si dos manos tienen botones diferentes como objetivo.
        foreach (Mano mano in manos)
            if (mano.Pinza.Candidato != null && mano.Pinza.Candidato != confirmada) ambigua = true;
        foreach (Mano mano in manos) mano.Pinza.Reiniciar();
        if (!ambigua) Encolar(confirmada.Seleccionar);
    }

    private Control ObjetivoDeMano(Mano mano)
    {
        // Cerca del panel se usa la punta del índice. La proximidad SOLO
        // identifica el objetivo; jamás confirma una alternativa.
        OVRSkeleton esqueleto = mano.Esqueleto;
        if (esqueleto != null && esqueleto.IsInitialized && esqueleto.IsDataValid && esqueleto.Bones != null)
        {
            foreach (OVRBone hueso in esqueleto.Bones)
            {
                if (hueso.Id != OVRSkeleton.BoneId.Hand_IndexTip &&
                    hueso.Id != OVRSkeleton.BoneId.XRHand_IndexTip) continue;
                if (hueso.Transform == null) continue;
                Control cercano = ObjetivoCercano(hueso.Transform.position);
                if (cercano != null) return cercano;
                break;
            }
        }
        // A distancia, apuntar con el rayo de la mano y cerrar el índice/pulgar.
        if (!mano.Seguimiento.IsPointerPoseValid || mano.Seguimiento.PointerPose == null) return null;
        Transform apunta = mano.Seguimiento.PointerPose;
        return ObjetivoDesdeRayo(new Ray(apunta.position, apunta.forward));
    }

    private Control ObjetivoCercano(Vector3 punto)
    {
        Control mejor = null;
        float menor = .07f; // máxima distancia al plano de un botón
        foreach (Control c in controles)
        {
            Transform t = c.Collider.transform;
            Vector3 local = t.InverseTransformPoint(punto) - c.Collider.center;
            Vector3 mitad = c.Collider.size * .5f;
            if (Mathf.Abs(local.x) > mitad.x || Mathf.Abs(local.y) > mitad.y) continue;
            float distancia = Mathf.Abs(local.z * t.lossyScale.z);
            if (distancia < menor) { menor = distancia; mejor = c; }
        }
        return mejor;
    }

    private Control ObjetivoDesdeRayo(Ray rayo)
    {
        Control elegido = null;
        float menor = float.MaxValue;
        foreach (Control c in controles)
            if (c.Collider != null && c.Collider.Raycast(rayo, out RaycastHit hit, 3f) && hit.distance < menor)
            { elegido = c; menor = hit.distance; }
        return elegido;
    }

    private void Encolar(Action accion)
    {
        if (accionPendiente == null && vista != null) accionPendiente = accion;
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
        foreach (Mano mano in manos) { mano.Pinza.Reiniciar(); mano.Objetivo = null; }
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

    private void Boton(string etiqueta, float x, float y, float w, float h, Color color, Action accion,
        float tamano = 35f)
    {
        Image imagen = CrearImagen("Boton_" + etiqueta, x, y, w, h, color);
        Texto(etiqueta, 22, 0, w - 44, h, tamano, Blanco, FontStyles.Bold, imagen.transform, TextAlignmentOptions.MidlineLeft);
        if (accion == null) return; // Decisión ya registrada, sin objetivo seleccionable.
        // Sin PokeInteractable ni callback de contacto: el collider solo localiza
        // el botón, y PinzaDeliberada exige gesto nuevo, dirigido y sostenido.
        var superficie = new GameObject("Objetivo de pinza");
        superficie.transform.SetParent(imagen.transform, false);
        superficie.transform.localPosition = new Vector3(w * .5f, -h * .5f, -3f);
        var collider = superficie.AddComponent<BoxCollider>();
        collider.size = new Vector3(w, h, 6f);
        collider.isTrigger = true;
        controles.Add(new Control { Collider = collider, Seleccionar = accion, Imagen = imagen, ColorBase = color });
    }
}

/// <summary>Exige una mano abierta primero, una pinza nueva y 180 ms sobre el mismo objetivo.</summary>
internal sealed class PinzaDeliberada<T> where T : class
{
    private bool preparada;
    private float inicio;
    internal T Candidato { get; private set; }

    public void Reiniciar()
    {
        preparada = false;
        Candidato = null;
    }

    public T Actualizar(bool seguimientoValido, bool pinza, T objetivo, float tiempo)
    {
        if (!seguimientoValido) { Reiniciar(); return null; }
        if (!pinza) { preparada = true; Candidato = null; return null; }
        if (preparada)
        {
            preparada = false;
            Candidato = objetivo;
            inicio = tiempo;
        }
        if (Candidato == null) return null;
        if (!ReferenceEquals(Candidato, objetivo)) { Candidato = null; return null; }
        if (tiempo - inicio < .18f) return null;
        T elegido = Candidato;
        Candidato = null; // un único resultado por cierre, hasta observar una nueva apertura
        return elegido;
    }
}

/// <summary>Orden de las cinco decisiones del caso; NaCl avanza solamente tras su confirmación física.</summary>
internal sealed class SecuenciaManejoTransfusion
{
    public int Paso { get; private set; }
    public bool Terminada => Paso == 5;
    public bool EsSiguiente(int indice) => !Terminada && indice == Paso;
    public void Reiniciar() => Paso = 0;
    public bool ConfirmarNaCl()
    {
        if (Paso != 0) return false;
        Paso = 1;
        return true;
    }
    public bool RegistrarSeleccion(int indice)
    {
        if (indice == 0 || !EsSiguiente(indice)) return false;
        Paso++;
        return true;
    }
}
