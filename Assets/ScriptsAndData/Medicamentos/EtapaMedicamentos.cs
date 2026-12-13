using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Oculus.Interaction;
using TMPro;
using UnityEngine;
using UnityEngine.Events;

/// <summary>
/// Escenario 2 — Selección y administración del medicamento (flujo del grupo 12-13, parte de Joaquín).
///
/// 1. Aparece un panel con el botón MEDICAMENTOS.
/// 2. Al presionarlo: el botón desaparece, se muestran las instrucciones y se habilitan
///    los 4 medicamentos del segundo cajón del coche de paro.
/// 3. El estudiante agarra uno y lo lleva a la bolsa de NaCl 0,9 % (zona de administración).
///    - MedicationID == Paracetamol  → el frasco desaparece, se apaga la alarma y el paciente
///      se recupera de forma progresiva (signos vitales y enrojecimiento).
///    - Otro medicamento            → alarma; el paciente sigue en reacción; puede volver a intentarlo.
///
/// Inicio: cuando exista el panel de Ximena (CONTINUAR de las 5 acciones), ese botón debe llamar a
/// HabilitarEtapa(). Mientras tanto, si iniciarConReaccion está activo, el panel aparece solo
/// unos segundos después de que el médico activa la reacción.
/// </summary>
public class EtapaMedicamentos : MonoBehaviour
{
    public enum Fase { Esperando, BotonVisible, Eligiendo, Recuperando, Recuperado }

    [Header("Panel")]
    public GameObject panel;
    public GameObject botonMedicamentos;
    public TMP_Text tituloPanel;
    public TMP_Text textoPanel;
    public float distanciaPanel = 0.6f;

    [Header("Medicamentos")]
    public MedicamentoAdministrable[] medicamentos;
    public string medicamentoCorrecto = "Paracetamol";
    [Tooltip("Distancia (m) a la bolsa de NaCl a la que se considera administrado")]
    public float radioAdministracion = 0.15f;
    [Tooltip("Segundos hasta que un medicamento incorrecto vuelve al cajón")]
    public float volverIncorrectoEn = 2f;

    [Header("Inicio temporal (hasta que existan los paneles de las 5 acciones)")]
    public bool iniciarConReaccion = true;
    public float segundosTrasReaccion = 25f;

    [Header("Recuperación: valores estables del flujo (PA 118/72, FC 88, FR 18, T 36,7, SpO2 98)")]
    public float duracionRecuperacion = 20f;
    public int bpmEstable = 88, spo2Estable = 98, sistolicaEstable = 118, diastolicaEstable = 72, frEstable = 18;
    public float temperaturaEstable = 36.7f;

    [Header("Registro")]
    public bool registrarEnArchivo = true;
    public const string ArchivoRegistro = "respuestas_escenario2_medicamentos.jsonl";

    public UnityEvent alRecuperarse = new UnityEvent();

    public Fase Actual { get; private set; } = Fase.Esperando;
    public bool AlarmaSonando => alarma != null && alarma.isPlaying;
    public int Intentos { get; private set; }
    public string UltimoAdministrado { get; private set; }

    AudioSource alarma;
    Transform puntoAdministracion;
    Renderer bolsa;
    readonly List<PokeInteractable> pokes = new List<PokeInteractable>();

    void Awake()
    {
        if (panel) panel.SetActive(false);
        alarma = gameObject.AddComponent<AudioSource>();
        alarma.playOnAwake = false;
        alarma.loop = true;
        alarma.spatialBlend = 0f;
        alarma.volume = 0.45f;
        alarma.clip = CrearSonidoAlarma();
    }

    void Start()
    {
        if (botonMedicamentos)
            foreach (var p in botonMedicamentos.GetComponentsInChildren<PokeInteractable>(true))
            {
                pokes.Add(p);
                p.WhenStateChanged += e => { if (e.NewState == InteractableState.Select) PresionarMedicamentos(); };
            }
        foreach (var m in medicamentos) if (m) m.Habilitar(false);
        if (iniciarConReaccion) StartCoroutine(EsperarReaccion());
    }

    IEnumerator EsperarReaccion()
    {
        while (!HayReaccionActiva()) yield return new WaitForSeconds(0.5f);
        Debug.Log($"[Medicamentos] Reacción detectada; el panel MEDICAMENTOS aparece en {segundosTrasReaccion:0} s.", this);
        yield return new WaitForSeconds(segundosTrasReaccion);
        if (Actual == Fase.Esperando) HabilitarEtapa();
    }

    static bool HayReaccionActiva()
    {
        foreach (var m in FindObjectsOfType<MonitorTextos>())
            if (m.EstadoReaccionActivo) return true;
        return false;
    }

    /// <summary>Llamar desde el CONTINUAR del panel de las 5 acciones (Ximena).</summary>
    [ContextMenu("Habilitar etapa ahora")]
    public void HabilitarEtapa()
    {
        if (Actual != Fase.Esperando) return;
        if (FusionBootstrap.CurrentRole == AppRole.Doctor)
        {
            Debug.Log("[Medicamentos] Rol Doctor: la etapa de medicamentos es solo del estudiante.", this);
            return;
        }
        Actual = Fase.BotonVisible;
        if (tituloPanel) tituloPanel.text = "TRATAMIENTO FARMACOLÓGICO";
        if (textoPanel) textoPanel.text = "";
        if (botonMedicamentos) botonMedicamentos.SetActive(true);
        foreach (var p in pokes) if (p) p.enabled = true;
        ColocarAlFrente();
        if (panel) panel.SetActive(true);
        Debug.Log("[Medicamentos] Panel MEDICAMENTOS visible.", this);
    }

    public void PresionarMedicamentos()
    {
        if (Actual != Fase.BotonVisible) return;
        Actual = Fase.Eligiendo;
        foreach (var p in pokes) if (p) p.enabled = false;
        if (botonMedicamentos) botonMedicamentos.SetActive(false);
        if (tituloPanel) tituloPanel.text = "MEDICAMENTOS";
        if (textoPanel) textoPanel.text =
            "1. Dirígete al coche de paro.\n" +
            "2. Abre el segundo cajón.\n" +
            "3. Encontrarás cuatro medicamentos: elige uno.\n" +
            "4. Tómalo con la mano.\n" +
            "5. Llévalo a la bolsa de NaCl 0,9 %.";
        foreach (var m in medicamentos) if (m) m.Habilitar(true);
        BuscarZonaAdministracion();
        Debug.Log("[Medicamentos] Instrucciones visibles; medicamentos habilitados.", this);
    }

    void Update()
    {
        if (Actual != Fase.Eligiendo) return;
        if (!puntoAdministracion && !bolsa) { BuscarZonaAdministracion(); if (!puntoAdministracion && !bolsa) return; }
        foreach (var m in medicamentos)
        {
            if (!m || !m.Habilitado || !m.gameObject.activeInHierarchy) continue;
            if (EnZona(m.Centro)) { Administrar(m); break; }
        }
    }

    /// <summary>Zona de administración: el punto de la bolsa de NaCl (o la propia bolsa).</summary>
    public bool EnZona(Vector3 p)
    {
        if (puntoAdministracion && (p - puntoAdministracion.position).sqrMagnitude <= radioAdministracion * radioAdministracion)
            return true;
        if (bolsa)
        {
            var b = bolsa.bounds; b.Expand(radioAdministracion * 0.6f);
            if (b.Contains(p)) return true;
        }
        return false;
    }

    public Vector3 PosicionZona => puntoAdministracion ? puntoAdministracion.position : bolsa ? bolsa.bounds.center : Vector3.zero;

    void BuscarZonaAdministracion()
    {
        var salina = FindObjectOfType<VisualSalinaIndependiente>();
        if (!salina) return;
        puntoAdministracion = salina.PuntoAdministracionNaCl;
        foreach (var r in salina.GetComponentsInChildren<Renderer>(true))
            if (r.name == "Recipiente_Transparente") { bolsa = r; break; }
        Debug.Log($"[Medicamentos] Zona de administración: punto={(puntoAdministracion ? puntoAdministracion.name : "no")} bolsa={(bolsa ? bolsa.name : "no")}", this);
    }

    public void Administrar(MedicamentoAdministrable m)
    {
        if (Actual != Fase.Eligiendo || !m) return;
        Intentos++;
        UltimoAdministrado = m.idMedicamento;
        bool correcto = string.Equals(m.idMedicamento, medicamentoCorrecto, StringComparison.OrdinalIgnoreCase);
        Registrar(m.idMedicamento, correcto);

        if (correcto)
        {
            m.Administrar(0f);
            alarma.Stop();
            foreach (var otro in medicamentos) if (otro && otro != m) otro.Habilitar(false);
            if (textoPanel) textoPanel.text = $"Suministrando medicamento ({m.idMedicamento}) por vía intravenosa…";
            Debug.Log($"[Medicamentos] {m.idMedicamento} administrado → recuperación (intento {Intentos}).", this);
            StartCoroutine(Recuperar());
        }
        else
        {
            m.Administrar(volverIncorrectoEn);
            if (!alarma.isPlaying) alarma.Play();
            if (textoPanel) textoPanel.text =
                $"ALARMA: se administró {m.idMedicamento}.\n" +
                "El paciente sigue con la reacción.\n\n" +
                "Vuelve al segundo cajón y elige otro medicamento.";
            Debug.Log($"[Medicamentos] {m.idMedicamento} administrado → alarma (intento {Intentos}).", this);
        }
    }

    IEnumerator Recuperar()
    {
        Actual = Fase.Recuperando;
        var monitores = new List<MonitorTextos>();
        foreach (var mt in FindObjectsOfType<MonitorTextos>()) if (mt.BPMActual > 0) monitores.Add(mt);

        // El monitor reproduce su perfil de reacción cada 2 s; se pausa mientras bajan los valores.
        var inicio = new Dictionary<MonitorTextos, float[]>();
        foreach (var mt in monitores)
        {
            inicio[mt] = new float[] { mt.BPMActual, mt.OxigenoActual, mt.SistolicaActual, mt.DiastolicaActual, mt.RespiracionActual, mt.TemperaturaActual };
            mt.enabled = false;
        }
        float t0 = Time.time;
        while (true)
        {
            float k = duracionRecuperacion <= 0f ? 1f : Mathf.Clamp01((Time.time - t0) / duracionRecuperacion);
            float s = Mathf.SmoothStep(0f, 1f, k);
            foreach (var mt in monitores)
            {
                var a = inicio[mt];
                mt.AplicarSignosVitales(
                    Mathf.RoundToInt(Mathf.Lerp(a[0], bpmEstable, s)),
                    Mathf.RoundToInt(Mathf.Lerp(a[1], spo2Estable, s)),
                    Mathf.RoundToInt(Mathf.Lerp(a[2], sistolicaEstable, s)),
                    Mathf.RoundToInt(Mathf.Lerp(a[3], diastolicaEstable, s)),
                    Mathf.RoundToInt(Mathf.Lerp(a[4], frEstable, s)),
                    Mathf.Lerp(a[5], temperaturaEstable, s));
            }
            if (k >= 1f) break;
            yield return new WaitForSeconds(0.5f);
        }
        foreach (var mt in monitores) { mt.enabled = true; mt.MostrarRecuperacion(); }

        // Monitores sin perfil clínico (por si alguno no está enlazado al MonitorTextos)
        foreach (var tm in FindObjectsOfType<TemperatureMonitor>()) if (!tm.perfilClinico) tm.DesactivarFiebreAdversa();
        foreach (var ecg in FindObjectsOfType<ControladorECG>()) if (!ecg.perfilClinico) ecg.DesactivarTaquicardiaAdversa();

        Actual = Fase.Recuperado;
        if (textoPanel) textoPanel.text = "Paracetamol administrado.\n\nEl paciente mejora: la temperatura y los signos vitales volvieron a valores estables.";
        Debug.Log("[Medicamentos] Recuperación completa.", this);
        alRecuperarse.Invoke();
    }

    void ColocarAlFrente()
    {
        var cam = Camera.main;
        if (!panel || !cam) return;
        var f = cam.transform.forward; f.y = 0f;
        if (f.sqrMagnitude < 1e-4f) f = Vector3.forward;
        f.Normalize();
        panel.transform.position = cam.transform.position + f * distanciaPanel + Vector3.down * 0.12f;
        panel.transform.rotation = Quaternion.LookRotation(f, Vector3.up);
    }

    void Registrar(string id, bool correcto)
    {
        if (!registrarEnArchivo) return;
        try
        {
            string linea = "{\"fecha\":\"" + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss") +
                           "\",\"escenario\":2,\"paso\":\"medicamento\",\"medicamento\":\"" + id +
                           "\",\"correcto\":" + (correcto ? "true" : "false") + ",\"intento\":" + Intentos + "}";
            File.AppendAllText(Path.Combine(Application.persistentDataPath, ArchivoRegistro), linea + "\n");
        }
        catch (Exception e) { Debug.LogWarning("[Medicamentos] No se pudo registrar: " + e.Message, this); }
    }

    static AudioClip CrearSonidoAlarma()
    {
        const int hz = 44100;
        int n = Mathf.RoundToInt(hz * 0.9f);
        var datos = new float[n];
        for (int i = 0; i < n; i++)
        {
            float t = (float)i / hz;
            float f = t < 0.22f ? 880f : (t >= 0.32f && t < 0.54f) ? 660f : 0f;
            if (f <= 0f) continue;
            float local = t < 0.22f ? t : t - 0.32f;
            float env = Mathf.Clamp01(local / 0.01f) * Mathf.Clamp01((0.22f - local) / 0.02f);
            datos[i] = Mathf.Sin(2f * Mathf.PI * f * t) * 0.6f * env;
        }
        var clip = AudioClip.Create("AlarmaMedicamento", n, 1, hz, false);
        clip.SetData(datos, 0);
        return clip;
    }
}
