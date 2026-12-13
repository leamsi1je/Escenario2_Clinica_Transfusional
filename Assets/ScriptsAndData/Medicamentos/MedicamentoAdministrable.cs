using System.Collections;
using System.Collections.Generic;
using Oculus.Interaction;
using TMPro;
using UnityEngine;

/// <summary>
/// Un medicamento físico del coche de paro (Escenario 2, parte de medicamentos).
/// Guarda su lugar en el cajón, se puede habilitar/deshabilitar para agarrarlo
/// y vuelve solo al cajón si el estudiante lo suelta en otro sitio.
/// La lógica de correcto/incorrecto la decide EtapaMedicamentos.
/// </summary>
public class MedicamentoAdministrable : MonoBehaviour
{
    [Tooltip("MedicationID: Paracetamol, Furosemida, Adrenalina o Hidrocortisona")]
    public string idMedicamento = "Paracetamol";
    public TMP_Text etiqueta;
    [Tooltip("Segundos que espera suelto fuera del cajón antes de volver a su lugar")]
    public float volverTrasSoltar = 3f;

    Transform padre;
    Vector3 posLocal;
    Quaternion rotLocal;
    readonly List<Behaviour> interactuables = new List<Behaviour>();
    Grabbable grabbable;
    Renderer[] renderers;
    float sueltoDesde = -1f;

    public bool Habilitado { get; private set; }
    public bool Administrado { get; private set; }
    public bool Agarrado => grabbable != null && grabbable.SelectingPointsCount > 0;
    public bool EnSuLugar =>
        transform.parent == padre &&
        (transform.localPosition - posLocal).sqrMagnitude < 0.0001f;

    void Awake()
    {
        padre = transform.parent;
        posLocal = transform.localPosition;
        rotLocal = transform.localRotation;
        grabbable = GetComponent<Grabbable>();
        renderers = GetComponentsInChildren<Renderer>(true);
        foreach (var b in GetComponents<Behaviour>())
            if (b is IInteractable && b.GetType() != typeof(Grabbable)) interactuables.Add(b);
        Habilitar(false);
    }

    public void Habilitar(bool activo)
    {
        Habilitado = activo;
        foreach (var b in interactuables) if (b) b.enabled = activo;
        MostrarEtiqueta(activo && renderers.Length > 0 && renderers[0] && renderers[0].enabled);
    }

    // La etiqueta no es hija del frasco (los modelos tienen escalas raras); se maneja aparte.
    void MostrarEtiqueta(bool v) { if (etiqueta) etiqueta.gameObject.SetActive(v); }
    void OnDisable() => MostrarEtiqueta(false);
    void OnEnable() => MostrarEtiqueta(Habilitado);

    /// <summary>Centro visible del frasco (para medir la distancia a la bolsa).</summary>
    public Vector3 Centro
    {
        get
        {
            bool hay = false; Bounds b = default;
            foreach (var r in renderers)
            {
                if (!r || !r.enabled) continue;
                if (!hay) { b = r.bounds; hay = true; } else b.Encapsulate(r.bounds);
            }
            return hay ? b.center : transform.position;
        }
    }

    /// <summary>Lo "inyecta" en la bolsa: desaparece. Si vuelveEn &gt; 0 reaparece en el cajón.</summary>
    public void Administrar(float vuelveEn)
    {
        Administrado = vuelveEn <= 0f;
        Habilitar(false);
        if (vuelveEn > 0f && isActiveAndEnabled)
        {
            // Se oculta sin desactivar el objeto para poder usar la corrutina.
            Mostrar(false);
            StartCoroutine(VolverLuego(vuelveEn));
        }
        else gameObject.SetActive(false);
    }

    IEnumerator VolverLuego(float s)
    {
        yield return new WaitForSeconds(s);
        VolverAlCajon();
        Mostrar(true);
        Habilitar(true);
    }

    public void VolverAlCajon()
    {
        if (transform.parent != padre) transform.SetParent(padre, false);
        transform.localPosition = posLocal;
        transform.localRotation = rotLocal;
        var rb = GetComponent<Rigidbody>();
        if (rb && !rb.isKinematic) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        sueltoDesde = -1f;
    }

    void Mostrar(bool v)
    {
        foreach (var r in renderers) if (r) r.enabled = v;
        foreach (var c in GetComponentsInChildren<Collider>(true)) c.enabled = v;
        MostrarEtiqueta(v && Habilitado);
    }

    void Update()
    {
        // Si lo suelta en el aire o en el piso, vuelve a su lugar en el cajón.
        if (!Habilitado || Agarrado || EnSuLugar) { sueltoDesde = -1f; return; }
        if (sueltoDesde < 0f) sueltoDesde = Time.time;
        else if (Time.time - sueltoDesde > volverTrasSoltar) VolverAlCajon();
    }

    void LateUpdate()
    {
        if (!etiqueta || !etiqueta.gameObject.activeSelf) return;
        var cam = Camera.main;
        float alto = 0.04f;
        foreach (var r in renderers)
            if (r && r.enabled) alto = Mathf.Max(alto, r.bounds.extents.y + 0.025f);
        etiqueta.transform.position = Centro + Vector3.up * alto;
        if (cam) etiqueta.transform.rotation = Quaternion.LookRotation(etiqueta.transform.position - cam.transform.position, Vector3.up);
    }
}
