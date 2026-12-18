using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Oculus.Interaction;
using TMPro;
using UnityEngine;

/// <summary>
/// Escenario 2 — Paneles y lógica de la secuencia de acciones clínicas (flujo del grupo 12-13, parte de Ximena).
///
///  Evaluación   : tras el interrogatorio, panel FUNCIONES VITALES + EXAMEN FÍSICO → CONTINUAR.
///  Conducta     : 4 alternativas (A continuar, B disminuir, C suspender, D antibióticos). Correcta: C.
///                 Al elegir C se pide cerrar la sangre con la mano (regulador de Leonardo); cuando se cierra,
///                 se pasa al siguiente panel.
///  Acciones     : las 5 acciones en orden aleatorio (no se muestra el orden). √ si es la esperada, X si no.
///                 "Mantener la vía venosa permeable con NaCl 0,9 %" activa la solución salina.
///  Final        : CONTINUAR → etapa de medicamentos (EtapaMedicamentos.HabilitarEtapa).
/// </summary>
public class SecuenciaClinicaEscenario2 : MonoBehaviour
{
    public enum Fase { Esperando, Evaluacion, Conducta, SuspendiendoSangre, Acciones, AccionesCompletas, Terminado }

    [Header("Panel (lo crea Herramientas > Escenario 2 > Armar paneles de la secuencia clínica)")]
    public GameObject panel;
    public TMP_Text titulo;
    public TMP_Text texto;
    public GameObject[] botones = new GameObject[5];
    public TMP_Text[] letras = new TMP_Text[5];
    public TMP_Text[] etiquetas = new TMP_Text[5];
    public TMP_Text[] marcas = new TMP_Text[5];
    public GameObject botonContinuar;
    public float distanciaPanel = 0.6f;

    [Header("Cuándo aparece el primer panel")]
    [Tooltip("Segundos sin nuevas preguntas (después de 'Me siento caliente') para dar por terminado el interrogatorio")]
    public float silencioFinInterrogatorio = 15f;
    [Tooltip("Si la voz falla, el panel aparece igual este tiempo después de la reacción")]
    public float esperaMaximaInterrogatorio = 90f;

    [Header("Contenido (según el flujo)")]
    [TextArea(6, 12)]
    public string textoEvaluacion =
        "<b>FUNCIONES VITALES</b>\n" +
        "PA: 116/70 mmHg\nFC: 102 lpm\nFR: 20 rpm\nTemperatura: 38,5 °C\nSpO2: 97 %\n\n" +
        "<b>EXAMEN FÍSICO</b>\nPiel caliente.";
    public string[] opcionesConducta =
    {
        "Continuar la transfusión y observar.",
        "Disminuir la velocidad de transfusión.",
        "Suspender inmediatamente la transfusión.",
        "Administrar antibióticos.",
    };
    public int opcionCorrecta = 2; // C
    [Tooltip("En el ORDEN ESPERADO (el panel las muestra mezcladas)")]
    public string[] accionesEnOrden =
    {
        "Mantener la vía venosa permeable con solución salina 0,9 %.",
        "Verificar la identificación del paciente y de la unidad transfundida.",
        "Monitorizar signos vitales.",
        "Notificar al médico responsable.",
        "Comunicar el evento al Banco de Sangre.",
    };
    public int indiceAccionNaCl = 0;

    [Header("Registro")]
    public bool registrarEnArchivo = true;
    public const string ArchivoRegistro = "respuestas_escenario2.jsonl";

    public Fase Actual { get; private set; } = Fase.Esperando;
    public int SiguienteAccionEsperada => siguienteAccion;
    /// <summary>Índice de acción (en orden esperado) que muestra cada fila.</summary>
    public int[] OrdenMostrado => ordenMostrado;

    static readonly Color Verde = new Color(0.35f, 0.9f, 0.45f);
    static readonly Color Rojo = new Color(1f, 0.35f, 0.35f);

    ControladorInfusionVisual infusion;
    DialogflowIntentClient voz;
    TransfusionVoiceControl controlVoz;
    readonly List<(PokeInteractable poke, int fila)> pokes = new List<(PokeInteractable, int)>();
    readonly bool[] filaHecha = new bool[5];
    int[] ordenMostrado = { 0, 1, 2, 3, 4 };
    int siguienteAccion;
    int intentosConducta, intentosAcciones;
    bool molestiasRespondidas;
    float ultimaRespuesta = -1f, inicioReaccion = -1f, ultimoToque = -10f;
    Coroutine[] borrarMarca = new Coroutine[5];

    void Awake()
    {
        if (panel) panel.SetActive(false);
    }

    void Start()
    {
        for (int i = 0; i < botones.Length; i++)
        {
            if (!botones[i]) continue;
            int fila = i;
            foreach (var p in botones[i].GetComponentsInChildren<PokeInteractable>(true))
            {
                pokes.Add((p, fila));
                p.WhenStateChanged += e => { if (e.NewState == InteractableState.Select) Presionar(fila); };
            }
        }
        if (botonContinuar)
            foreach (var p in botonContinuar.GetComponentsInChildren<PokeInteractable>(true))
            {
                pokes.Add((p, -1));
                p.WhenStateChanged += e => { if (e.NewState == InteractableState.Select) PresionarContinuar(); };
            }

        infusion = FindObjectOfType<ControladorInfusionVisual>();
        if (infusion) infusion.alCompletarAccionManual.AddListener(AlCompletarAccionManual);
        voz = FindObjectOfType<DialogflowIntentClient>();
        if (voz && voz.onSubtitle != null) voz.onSubtitle.AddListener(AlResponderPaciente);
        controlVoz = FindObjectOfType<TransfusionVoiceControl>();
        StartCoroutine(EsperarFinInterrogatorio());
    }

    // ---------------- 1) Fin del interrogatorio ----------------

    void AlResponderPaciente(string subtitulo)
    {
        if (Actual != Fase.Esperando) return;
        if (!string.IsNullOrEmpty(subtitulo) && subtitulo.ToLowerInvariant().Contains("caliente")) molestiasRespondidas = true;
        ultimaRespuesta = Time.time;
    }

    IEnumerator EsperarFinInterrogatorio()
    {
        while (Actual == Fase.Esperando)
        {
            bool reaccion = HayReaccionActiva();
            if (reaccion && inicioReaccion < 0f) inicioReaccion = Time.time;
            if (reaccion && FusionBootstrap.CurrentRole != AppRole.Doctor)
            {
                bool terminoPreguntas = molestiasRespondidas && Time.time - ultimaRespuesta >= silencioFinInterrogatorio;
                bool vozFallo = Time.time - inicioReaccion >= esperaMaximaInterrogatorio;
                if (terminoPreguntas || vozFallo)
                {
                    if (!terminoPreguntas) Debug.Log("[Secuencia] No hubo respuesta de 'Me siento caliente'; se muestra la evaluación por tiempo.", this);
                    MostrarEvaluacion();
                    yield break;
                }
            }
            yield return new WaitForSeconds(0.5f);
        }
    }

    static bool HayReaccionActiva()
    {
        foreach (var m in FindObjectsOfType<MonitorTextos>()) if (m.EstadoReaccionActivo) return true;
        return false;
    }

    // ---------------- 2) Evaluación de signos clínicos ----------------

    [ContextMenu("Mostrar evaluación ahora")]
    public void MostrarEvaluacion()
    {
        if (Actual != Fase.Esperando) return;
        Actual = Fase.Evaluacion;
        titulo.text = "EVALUACIÓN DEL PACIENTE";
        texto.text = textoEvaluacion;
        MostrarFilas(0);
        MostrarContinuar(true);
        AbrirPanel();
        Debug.Log("[Secuencia] Panel FUNCIONES VITALES + EXAMEN FÍSICO.", this);
    }

    // ---------------- 3) Suspensión de la transfusión ----------------

    void MostrarConducta()
    {
        Actual = Fase.Conducta;
        if (controlVoz) controlVoz.FinalizarInterrogatorio();
        titulo.text = "¿CUÁL ES LA CONDUCTA INMEDIATA?";
        texto.text = "Elige una alternativa.";
        MostrarContinuar(false);
        MostrarFilas(opcionesConducta.Length);
        for (int i = 0; i < opcionesConducta.Length; i++)
        {
            letras[i].text = ((char)('A' + i)).ToString();
            etiquetas[i].text = opcionesConducta[i];
        }
        AbrirPanel();
        Debug.Log("[Secuencia] Panel de las 4 alternativas.", this);
    }

    void ElegirConducta(int i)
    {
        intentosConducta++;
        bool ok = i == opcionCorrecta;
        Registrar("conducta", ((char)('A' + i)) + ": " + opcionesConducta[i], ok, intentosConducta);
        if (!ok) { Marcar(i, false); return; }

        Marcar(i, true);
        for (int f = 0; f < 5; f++) Habilitar(f, false);
        Actual = Fase.SuspendiendoSangre;
        bool esperarGesto = false;
        if (infusion)
        {
            infusion.SuspenderSangreValidada();
            esperarGesto = infusion.AccionManualPendiente == RegistroAccionesManuales.CerrarSangre;
        }
        if (esperarGesto)
        {
            texto.text = "<b>Suspende la transfusión:</b> baja con la mano el interruptor de la bolsa de SANGRE hasta cerrarlo.";
            Debug.Log("[Secuencia] Opción C → esperando que cierre la sangre con la mano.", this);
        }
        else
        {
            Debug.LogWarning("[Secuencia] No hay regulador de sangre listo; se continúa sin el gesto.", this);
            StartCoroutine(Luego(1.2f, MostrarAcciones));
        }
    }

    void AlCompletarAccionManual(string id)
    {
        if (id == RegistroAccionesManuales.CerrarSangre && Actual == Fase.SuspendiendoSangre)
        {
            Debug.Log("[Secuencia] Sangre cerrada → panel de acciones.", this);
            StartCoroutine(Luego(1f, MostrarAcciones));
        }
    }

    // ---------------- 4) Secuencia de acciones ----------------

    void MostrarAcciones()
    {
        if (Actual != Fase.SuspendiendoSangre) return;
        Actual = Fase.Acciones;
        siguienteAccion = 0;
        // Orden mezclado, nunca el correcto
        var rnd = new System.Random();
        do ordenMostrado = Enumerable.Range(0, accionesEnOrden.Length).OrderBy(_ => rnd.Next()).ToArray();
        while (ordenMostrado.SequenceEqual(Enumerable.Range(0, accionesEnOrden.Length)));

        titulo.text = "ACCIONES CLÍNICAS";
        texto.text = "Selecciona las acciones una por una, en el orden en que las realizarías.";
        MostrarFilas(accionesEnOrden.Length);
        for (int f = 0; f < accionesEnOrden.Length; f++)
        {
            letras[f].text = (f + 1).ToString();
            etiquetas[f].text = accionesEnOrden[ordenMostrado[f]];
        }
        MostrarContinuar(false);
        AbrirPanel();
        Debug.Log("[Secuencia] Panel de las 5 acciones (orden mostrado: " + string.Join(",", ordenMostrado) + ").", this);
    }

    void ElegirAccion(int fila)
    {
        if (filaHecha[fila]) return;
        int accion = ordenMostrado[fila];
        intentosAcciones++;
        bool ok = accion == siguienteAccion;
        Registrar("accion_" + (siguienteAccion + 1), accionesEnOrden[accion], ok, intentosAcciones);
        if (!ok) { Marcar(fila, false); return; }

        Marcar(fila, true);
        filaHecha[fila] = true;
        Habilitar(fila, false);
        siguienteAccion++;

        if (accion == indiceAccionNaCl && infusion)
        {
            infusion.ActivarNaClValidado();
            if (infusion.AccionManualPendiente == RegistroAccionesManuales.AbrirNaCl)
                texto.text = "Sube con la mano el interruptor de la bolsa de <b>NaCl 0,9 %</b> para abrir la solución salina.\nLuego continúa con las acciones.";
        }

        if (siguienteAccion >= accionesEnOrden.Length)
        {
            Actual = Fase.AccionesCompletas;
            texto.text = "Completaste todas las acciones.";
            MostrarContinuar(true);
            Debug.Log("[Secuencia] 5 acciones completas → CONTINUAR.", this);
        }
    }

    // ---------------- Botones ----------------

    public void Presionar(int fila)
    {
        if (Time.time - ultimoToque < 0.4f) return;
        ultimoToque = Time.time;
        if (fila < 0 || fila >= 5) return;
        if (Actual == Fase.Conducta && fila < opcionesConducta.Length) ElegirConducta(fila);
        else if (Actual == Fase.Acciones && fila < accionesEnOrden.Length) ElegirAccion(fila);
    }

    public void PresionarContinuar()
    {
        if (Time.time - ultimoToque < 0.4f) return;
        ultimoToque = Time.time;
        if (Actual == Fase.Evaluacion) MostrarConducta();
        else if (Actual == Fase.AccionesCompletas)
        {
            Actual = Fase.Terminado;
            panel.SetActive(false);
            var meds = FindObjectOfType<EtapaMedicamentos>();
            if (meds) meds.HabilitarEtapa();
            Debug.Log("[Secuencia] CONTINUAR → etapa de medicamentos.", this);
        }
    }

    // ---------------- Utilidades de panel ----------------

    void MostrarFilas(int n)
    {
        for (int f = 0; f < 5; f++)
        {
            bool v = f < n;
            filaHecha[f] = false;
            if (borrarMarca[f] != null) { StopCoroutine(borrarMarca[f]); borrarMarca[f] = null; }
            if (botones[f]) botones[f].SetActive(v);
            if (etiquetas[f]) { etiquetas[f].gameObject.SetActive(v); etiquetas[f].color = Color.white; }
            if (marcas[f]) marcas[f].text = "";
            Habilitar(f, v);
        }
    }

    void Habilitar(int fila, bool v)
    {
        foreach (var (p, f) in pokes) if (f == fila && p) p.enabled = v;
    }

    void MostrarContinuar(bool v)
    {
        if (botonContinuar) botonContinuar.SetActive(v);
        foreach (var (p, f) in pokes) if (f == -1 && p) p.enabled = v;
    }

    void Marcar(int fila, bool ok)
    {
        if (!marcas[fila]) return;
        if (borrarMarca[fila] != null) { StopCoroutine(borrarMarca[fila]); borrarMarca[fila] = null; }
        marcas[fila].text = ok ? "√" : "X";
        marcas[fila].color = ok ? Verde : Rojo;
        if (etiquetas[fila]) etiquetas[fila].color = ok ? Verde : Color.white;
        if (!ok) borrarMarca[fila] = StartCoroutine(Luego(1.5f, () => { if (marcas[fila]) marcas[fila].text = ""; }));
    }

    void AbrirPanel()
    {
        var cam = Camera.main;
        if (cam)
        {
            var f = cam.transform.forward; f.y = 0f;
            if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
            f.Normalize();
            panel.transform.position = cam.transform.position + f * distanciaPanel + Vector3.down * 0.15f;
            panel.transform.rotation = Quaternion.LookRotation(f, Vector3.up);
        }
        panel.SetActive(true);
    }

    IEnumerator Luego(float s, Action a)
    {
        yield return new WaitForSeconds(s);
        a();
    }

    void Registrar(string paso, string eleccion, bool correcto, int intento)
    {
        if (!registrarEnArchivo) return;
        try
        {
            string linea = "{\"fecha\":\"" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") + "\",\"escenario\":2,\"paso\":\"" + paso +
                           "\",\"eleccion\":\"" + eleccion.Replace("\"", "'") + "\",\"correcto\":" + (correcto ? "true" : "false") +
                           ",\"intento\":" + intento + "}";
            File.AppendAllText(Path.Combine(Application.persistentDataPath, ArchivoRegistro), linea + "\n");
        }
        catch (Exception e) { Debug.LogWarning("[Secuencia] No se pudo registrar: " + e.Message, this); }
    }
}
