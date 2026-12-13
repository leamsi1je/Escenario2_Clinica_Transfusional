using System.Collections;
using Oculus.Interaction;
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

    bool cargando;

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
        panel.SetActive(true);
        ColocarAlFrente();
        Debug.Log("[Transición] Panel IR A ESCENA 2 mostrado.");
    }

    // Tras la retroalimentación el estudiante vuelve a ponerse el visor: el panel reaparece al frente.
    void AlPonerseVisor()
    {
        if (panel && panel.activeSelf) ColocarAlFrente();
    }

    void ColocarAlFrente()
    {
        var cam = Camera.main ? Camera.main.transform : null;
        if (!cam) return;
        var fwd = Vector3.ProjectOnPlane(cam.forward, Vector3.up);
        if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.ProjectOnPlane(cam.up, Vector3.up);
        fwd.Normalize();
        panel.transform.position = cam.position + fwd * distancia;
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
