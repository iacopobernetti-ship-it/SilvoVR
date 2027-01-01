#if UNITY_EDITOR || UNITY_STANDALONE
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Artemis.Vr;

namespace Artemis.EditorTools
{
    /// <summary>
    /// Puntatore a MOUSE per collaudare in Editor senza visore e senza il simulatore XRI,
    /// e per usare la BUILD PER PC (Windows, senza visore) da una scrivania.
    ///
    /// Perche' esiste: l'interazione VR passa da XRI (interactor, ray, poke) e dalla lettura
    /// diretta dei dispositivi XR — due catene che senza HMD non si accendono, o si accendono a
    /// meta'. Per verificare la LOGICA (chi e' docente, chi segue le scene, chi puo' abbattere)
    /// non serve simulare la VR: serve poter premere i pulsanti. Questo componente fa quello e
    /// nient'altro.
    ///
    /// Cosa fa:
    ///  - clic sinistro sulla HUD world-space -> preme il pulsante sotto il cursore, chiamando
    ///    direttamente il suo onClick (niente EventSystem, niente XRUIInputModule: sono proprio
    ///    i pezzi che senza HMD non collaborano);
    ///  - clic sinistro TENUTO su uno Slider della HUD -> lo trascina (barra di scorrimento della
    ///    tabella Inventario e qualunque altro cursore);
    ///  - clic sinistro nel mondo -> equivale al grilletto: misura un fusto in area, propone o
    ///    martella un albero in Simulation;
    ///  - tasto destro tenuto premuto -> ruota la testa; WASD/QE -> cammina e sale/scende;
    ///  - solo nella build per PC: Esc chiude l'app.
    ///
    /// Usa l'INPUT SYSTEM (Mouse.current / Keyboard.current) e non la vecchia classe Input:
    /// il progetto ha "Active Input Handling = Input System Package", quindi ogni chiamata a
    /// UnityEngine.Input lancia un'eccezione a ogni frame.
    ///
    /// Racchiuso in #if UNITY_EDITOR || UNITY_STANDALONE, come in CaldanaVR: vale in Editor e
    /// nella build Windows, mentre la build Android per il Quest non lo contiene. Non si porta
    /// invece il file di CaldanaVR cosi' com'e': li' il "grilletto" chiama gli strumenti di
    /// Caldana, e in SilvoVR il survey resterebbe muto. Qui resta il PullTrigger di SilvoVR.
    ///
    /// Se un visore e' attivo (Link con XR avviato) si spegne da solo e l'app si usa in VR.
    /// Da mettere sull'oggetto App del prefab VrApp, oppure su un oggetto qualsiasi della Base.
    /// </summary>
    public class EditorMousePointer : MonoBehaviour
    {
        [Header("Attivazione")]
        [Tooltip("Spegnilo quando provi col visore collegato via Link, altrimenti mouse e " +
                 "controller si contendono le stesse azioni.")]
        [SerializeField] private bool active = true;
        [Tooltip("Disattiva da solo se rileva un visore collegato.")]
        [SerializeField] private bool disableWhenHmdPresent = true;

        [Header("Movimento")]
        [SerializeField] private float moveSpeed = 3f;
        [SerializeField] private float fastMultiplier = 3f;
        [SerializeField] private float lookSpeed = 3f;

        [Header("Puntamento nel mondo")]
        [SerializeField] private float maxRayDistance = 60f;

        [Header("Mirino")]
        [SerializeField] private bool drawCrosshair = true;
        [SerializeField] private Color crosshairColor = new Color(1f, 0.9f, 0.2f, 0.9f);

        private Camera cam;
        private Transform rig;
        private float yaw, pitch;
        private Texture2D dot;

        // Slider agganciato col clic sinistro: resta agganciato finche' il tasto e' tenuto,
        // anche se il cursore esce dalla barra — come un trascinamento normale. Senza questo,
        // uscire di un pixel dalla barra sottile la mollerebbe a meta' corsa.
        private Slider dragSlider;

        // ---- ciclo di vita ---------------------------------------------------------------------

        private void Start()
        {
            if (disableWhenHmdPresent && UnityEngine.XR.XRSettings.isDeviceActive)
            {
                Debug.Log("[EditorMousePointer] visore attivo: puntatore a mouse disattivato.");
                active = false;
            }
        }

        private void Update()
        {
#if !UNITY_EDITOR
            // Solo nella build per PC: Esc chiude. A schermo intero non c'e' altro modo evidente
            // di uscire; in Editor invece Esc serve a Unity, e li' si esce col pulsante di Play.
            // Sta PRIMA del controllo su active: anche con il visore collegato deve poter uscire.
            var keys = Keyboard.current;
            if (keys != null && keys.escapeKey.wasPressedThisFrame) { Application.Quit(); return; }
#endif
            if (!active) return;
            if (!EnsureRefs()) return;

            var mouse = Mouse.current;
            if (mouse == null) return;      // nessun mouse collegato: niente da fare

            Look(mouse);
            Move();

            // Trascinamento in corso: finche' il tasto e' tenuto il clic appartiene allo slider,
            // e non deve diventare ne' un pulsante ne' un grilletto nel mondo.
            if (dragSlider != null)
            {
                if (mouse.leftButton.isPressed && dragSlider.isActiveAndEnabled)
                    DragSlider(dragSlider, cam.ScreenPointToRay(mouse.position.ReadValue()));
                else
                    dragSlider = null;
                return;
            }

            if (mouse.leftButton.wasPressedThisFrame) Click(mouse);
        }

        private bool EnsureRefs()
        {
            if (cam == null) cam = Camera.main;
            if (cam == null) return false;
            if (rig == null)
            {
                var origin = FindFirstObjectByType<Unity.XR.CoreUtils.XROrigin>();
                rig = origin != null ? origin.transform : null;
            }
            return rig != null;
        }

        // ---- navigazione -----------------------------------------------------------------------

        /// Tasto destro premuto = mouse-look. Ruota il RIG in imbardata e la camera in
        /// beccheggio, cosi' il movimento resta orizzontale come in VR.
        private void Look(Mouse mouse)
        {
            if (!mouse.rightButton.isPressed) return;
            // delta e' in pixel per frame: si scala per avere una sensibilita' simile al vecchio
            // GetAxis("Mouse X"), che era gia' normalizzato.
            Vector2 d = mouse.delta.ReadValue() * 0.05f;
            yaw += d.x * lookSpeed;
            pitch = Mathf.Clamp(pitch - d.y * lookSpeed, -80f, 80f);
            rig.rotation = Quaternion.Euler(0f, yaw, 0f);
            cam.transform.localRotation = Quaternion.Euler(pitch, 0f, 0f);
        }

        private void Move()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            float s = moveSpeed * (kb.leftShiftKey.isPressed ? fastMultiplier : 1f) * Time.deltaTime;
            Vector3 fwd = Vector3.ProjectOnPlane(cam.transform.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(cam.transform.right, Vector3.up).normalized;

            Vector3 d = Vector3.zero;
            if (kb.wKey.isPressed) d += fwd;
            if (kb.sKey.isPressed) d -= fwd;
            if (kb.dKey.isPressed) d += right;
            if (kb.aKey.isPressed) d -= right;
            if (kb.eKey.isPressed) d += Vector3.up;
            if (kb.qKey.isPressed) d -= Vector3.up;

            if (d.sqrMagnitude < 0.001f) return;

            Vector3 motion = d.normalized * s;
            var cc = rig.GetComponentInChildren<CharacterController>();
            bool had = cc != null && cc.enabled;

            // Orizzontale: attraverso il CharacterController, cosi' le pareti dell'area e i tronchi
            // fermano il movimento come in VR (una scrittura diretta sul transform li attraversava,
            // e oltre le pareti la mesh non ha terreno).
            Vector3 horizontal = new Vector3(motion.x, 0f, motion.z);
            if (had && horizontal.sqrMagnitude > 0f) cc.Move(horizontal);
            else rig.position += horizontal;

            // Verticale (E/Q, volo di ispezione): scrittura diretta, come prima. Il
            // CharacterController impedisce le scritture dirette sul transform: si spegne per un
            // istante, come fa XrRigPlacer quando posa il rig.
            if (Mathf.Abs(motion.y) > 0f)
            {
                if (had) cc.enabled = false;
                rig.position += new Vector3(0f, motion.y, 0f);
                if (had) cc.enabled = true;
            }
        }

        // ---- clic -----------------------------------------------------------------------------------

        private void Click(Mouse mouse)
        {
            var ray = cam.ScreenPointToRay(mouse.position.ReadValue());

            if (PressHudButton(ray)) return;    // la HUD ha la precedenza, come col ray VR
            PullTrigger(ray);
        }

        /// Trova il controllo della HUD sotto il cursore e lo aziona DIRETTAMENTE.
        /// Si scavalca l'EventSystem di proposito: senza HMD l'XRUIInputModule non produce
        /// eventi, ed e' esattamente il pezzo che rende la HUD inutilizzabile.
        ///
        /// Gli Slider vanno cercati a parte: non sono Button, quindi la ricerca dei pulsanti
        /// non li vedeva e il clic sulla barra veniva solo "assorbito" dal pannello. Per questo
        /// la barra della tabella Inventario non si muoveva, in Editor come nella build.
        private bool PressHudButton(Ray ray)
        {
            var hud = VrHud.Instance;
            if (hud == null) return false;

            var canvasT = hud.transform.Find("VrHudCanvas");
            if (canvasT == null) return false;
            var rt = canvasT.GetComponent<RectTransform>();
            if (rt == null) return false;

            var plane = new Plane(-canvasT.forward, canvasT.position);
            if (!plane.Raycast(ray, out float enter)) return false;

            Vector3 hit = ray.GetPoint(enter);
            Vector3 local = rt.InverseTransformPoint(hit);
            var r = rt.rect;
            if (local.x < r.xMin || local.x > r.xMax || local.y < r.yMin || local.y > r.yMax) return false;

            // Prima gli slider: un clic sulla barra la aggancia e porta subito la maniglia li',
            // come fa Unity quando si clicca sul binario di uno Slider.
            foreach (var sl in canvasT.GetComponentsInChildren<Slider>(false))
            {
                if (!sl.interactable) continue;
                var srt = sl.GetComponent<RectTransform>();
                if (srt == null) continue;
                Vector3 sp = srt.InverseTransformPoint(hit);
                if (!srt.rect.Contains(new Vector2(sp.x, sp.y))) continue;
                dragSlider = sl;
                DragSlider(sl, ray);
                return true;
            }

            // Il pulsante piu' PROFONDO che contiene il punto: le righe della tabella stanno
            // dentro contenitori che a loro volta potrebbero essere cliccabili.
            Button best = null;
            foreach (var b in canvasT.GetComponentsInChildren<Button>(false))
            {
                if (!b.interactable) continue;
                var brt = b.GetComponent<RectTransform>();
                if (brt == null) continue;
                Vector3 bl = brt.InverseTransformPoint(hit);
                if (!brt.rect.Contains(new Vector2(bl.x, bl.y))) continue;
                if (best == null || brt.IsChildOf(best.transform)) best = b;
            }

            if (best == null) return true;      // colpito il pannello ma non un pulsante: assorbe
            best.onClick.Invoke();
            Debug.Log($"[EditorMousePointer] premuto '{best.name}'.");
            return true;
        }

        /// Porta lo slider nella posizione indicata dal cursore. Stesso calcolo dello Slider di
        /// Unity: la corsa utile e' il contenitore della maniglia ("Handle Slide Area"), non la
        /// barra intera, altrimenti con i margini la maniglia non arriverebbe sotto il cursore.
        /// Per le direzioni rovesciate (TopToBottom, RightToLeft) Unity disegna 1 - valore,
        /// quindi qui si fa l'inverso. Si scrive normalizedValue: fa scattare onValueChanged,
        /// che e' cio' che fa scorrere la tabella.
        private static void DragSlider(Slider s, Ray ray)
        {
            var track = s.handleRect != null && s.handleRect.parent is RectTransform p
                ? p : s.GetComponent<RectTransform>();

            var plane = new Plane(-track.forward, track.position);
            if (!plane.Raycast(ray, out float enter)) return;

            Vector3 local = track.InverseTransformPoint(ray.GetPoint(enter));
            var r = track.rect;
            bool vertical = s.direction == Slider.Direction.BottomToTop ||
                            s.direction == Slider.Direction.TopToBottom;
            bool reverse = s.direction == Slider.Direction.TopToBottom ||
                           s.direction == Slider.Direction.RightToLeft;

            float t = vertical
                ? (r.height > 0f ? (local.y - r.yMin) / r.height : 0f)
                : (r.width > 0f ? (local.x - r.xMin) / r.width : 0f);
            t = Mathf.Clamp01(t);
            s.normalizedValue = reverse ? 1f - t : t;
        }

        /// <summary>
        /// Equivalente del grilletto: gli strumenti espongono un ingresso diretto proprio perche'
        /// senza HMD la catena XRI non si accende.
        ///
        /// L'ORDINE E' IL PUNTO. La versione precedente provava PRIMA il VrSurveyTool e usciva
        /// se lo trovava — ma il VrSurveyTool vive nel prefab VrApp, quindi ESISTE IN OGNI SCENA,
        /// Simulation compresa. Risultato: in Simulation ogni clic diventava una misura
        /// dendrometrica invece di una martellata. Da fuori sembravano tre guasti diversi e
        /// scollegati: lo studente su PC "marcava" con un disco giallo che non si condivideva con
        /// nessuno (era l'anteprima di misura, non una proposta), il docente su PC non riusciva a
        /// martellare, e non riusciva nemmeno ad abbattere — perche' "Fell marked" resta inerte
        /// finche' i segni sono zero, e zero restavano.
        ///
        /// Il SimMarkTool invece e' locale alla scena Simulation (sta su SimTools): la sua
        /// presenza E' la scena. Cercarlo per primo equivale a scegliere lo strumento dal
        /// contesto, che e' l'unico criterio sensato.
        /// </summary>
        private void PullTrigger(Ray ray)
        {
            var mark = Artemis.Regeneration.SimMarkTool.Instance;
            if (mark != null) { mark.ExternalTrigger(ray); return; }

            var survey = Artemis.Inventory.VrSurveyTool.Instance;
            if (survey != null) survey.ExternalTrigger(ray);
        }

        // ---- mirino -----------------------------------------------------------------------------------

        private void OnGUI()
        {
            if (!active || !drawCrosshair) return;
            if (dot == null)
            {
                dot = new Texture2D(1, 1);
                dot.SetPixel(0, 0, crosshairColor);
                dot.Apply();
            }
            var mouse = Mouse.current;
            if (mouse == null) return;
            Vector2 p = mouse.position.ReadValue();
            GUI.DrawTexture(new Rect(p.x - 5, Screen.height - p.y - 1, 11, 2), dot);
            GUI.DrawTexture(new Rect(p.x - 1, Screen.height - p.y - 5, 2, 11), dot);

            // In inglese: nella build per PC la leggono utenti esterni (revisori, summer school).
            GUI.Label(new Rect(10, 10, 900, 20),
                "MOUSE: left = HUD button / trigger · drag = slider · hold right = look around · WASD = walk · Q/E = down/up · Shift = faster"
#if !UNITY_EDITOR
                + " · Esc = quit"
#endif
                );
        }
    }
}
#endif
