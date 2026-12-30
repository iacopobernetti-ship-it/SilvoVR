using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Artemis.Vr;

namespace Artemis.Session
{
    /// <summary>
    /// Scheda "Session": l'ingresso in aula. Finche' non si e' connessi e' l'UNICA scheda della
    /// HUD — gli altri pannelli aspettano — cosi' non c'e' modo di premere pulsanti che non
    /// avrebbero ancora senso.
    ///
    /// Prima si sceglie il NICKNAME (PlayerIdentity), con cui si firmano le annotazioni; poi due
    /// pulsanti: il docente apre l'aula, gli studenti vi si uniscono.
    /// A connessione avvenuta i pulsanti spariscono e restano lo stato e il numero di presenti.
    /// </summary>
    public class SessionPanel : MonoBehaviour
    {
        [SerializeField] private string tabTitle = "Session";

        private bool built;
        private float nextRefresh;
        private VrSession bound;

        private bool locked;
        private RectTransform buttonRow, nickRow;
        private Button createButton, joinButton;
        private TMP_Text stateLabel, roleLabel, hintLabel, nickLabel;
        private bool renaming;          // la tastiera aperta e' nostra
        private string nickError = "";

        private void Update()
        {
            if (!built) { TryBuild(); return; }

            var s = VrSession.Instance;
            if (s != bound)
            {
                if (bound != null) bound.OnStateChanged -= Refresh;
                bound = s;
                if (bound != null) bound.OnStateChanged += Refresh;
            }

            if (Time.time < nextRefresh) return;
            nextRefresh = Time.time + 0.3f;
            Refresh();
        }

        private void OnDestroy() { if (bound != null) bound.OnStateChanged -= Refresh; }

        /// Se il pannello si spegne mentre blocca, il blocco va tolto: altrimenti la HUD
        /// resterebbe con la sola scheda Session senza nessuno che la sblocchi.
        private void OnDisable()
        {
            if (!locked) return;
            locked = false;
            if (VrHud.Instance != null) VrHud.Instance.Unlock();
        }

        private void TryBuild()
        {
            var hud = VrHud.Instance;
            var flow = AreaFlow.Instance;
            if (hud == null || flow == null) return;

            // L'ingresso in aula si fa dalla Base: entrare o uscire da una sessione mentre la
            // classe e' in bosco creerebbe soltanto disallineamenti.
            if (!flow.IsOnBase) { enabled = false; return; }

            var page = hud.CreateTab(tabTitle);

            stateLabel = hud.MakeLabel(page, "", 20);
            roleLabel  = hud.MakeLabel(page, "", 17);

            // Prima il nickname, poi l'ingresso: Create e Join restano spenti finche' manca.
            nickLabel = hud.MakeLabel(page, "", 18);
            nickRow = hud.MakeRow(page, 56f);
            hud.MakeButton(nickRow, "Nickname", EditNickname);

            buttonRow = hud.MakeRow(page);
            createButton = hud.MakeButton(buttonRow, "Create\n(teacher)", () => { if (PlayerIdentity.IsValid) VrSession.Instance?.CreateAsTeacher(); }).button;
            joinButton = hud.MakeButton(buttonRow, "Join\n(student)", () => { if (PlayerIdentity.IsValid) VrSession.Instance?.JoinAsStudent(); }).button;

            hintLabel = hud.MakeLabel(page, "", 14);

            built = true;
            Refresh();
        }

        private void EditNickname()
        {
            var kb = VrHud.Instance != null ? VrHud.Instance.Keyboard : null;
            if (kb == null || VrSession.IsConnected) return;
            renaming = true;
            kb.Open("Your nickname", PlayerIdentity.Nickname, PlayerIdentity.MaxLength, PlayerIdentity.Allowed,
                    text =>
                    {
                        renaming = false;
                        nickError = PlayerIdentity.Set(text) ? "" : $"at least {PlayerIdentity.MinLength} characters";
                        Refresh();
                    },
                    () => renaming = false);
        }

        private void Refresh()
        {
            if (!built) return;

            // Finche' il lavoro non e' consentito la HUD mostra la sola scheda Session: le schede
            // Notes, Scenario e Climate non aspettano la sessione da se'.
            bool shouldLock = !VrSession.WorkAllowed;
            if (shouldLock != locked && VrHud.Instance != null)
            {
                if (shouldLock) VrHud.Instance.LockToTab(tabTitle);
                else VrHud.Instance.Unlock();
                locked = shouldLock;
            }

            var s = VrSession.Instance;

            if (s == null)
            {
                stateLabel.text = "session service unavailable";
                return;
            }

            bool connected = VrSession.IsConnected;
            if (buttonRow != null && buttonRow.gameObject.activeSelf == connected)
                buttonRow.gameObject.SetActive(!connected);

            // Il nickname vale per tutta la sessione: si cambia solo da scollegati.
            bool canRename = !connected && s.Current != VrSession.Phase.Working;
            if (nickRow.gameObject.activeSelf != canRename) nickRow.gameObject.SetActive(canRename);
            if (!canRename && renaming) { renaming = false; VrHud.Instance?.Keyboard?.Cancel(); }
            bool named = PlayerIdentity.IsValid;
            createButton.interactable = named;
            joinButton.interactable = named;
            nickLabel.text = named ? $"you are: <b>{PlayerIdentity.Nickname}</b>"
                                   : "choose a nickname to enter" + (nickError != "" ? $" ({nickError})" : "");

            switch (s.Current)
            {
                case VrSession.Phase.Working:
                    stateLabel.text = "connecting…";
                    hintLabel.text = "";
                    break;

                case VrSession.Phase.InSession:
                    stateLabel.text = $"in session · {s.PlayerCount} connected";
                    hintLabel.text = VrSession.IsTeacher
                        ? "you lead: choose the plot, everyone follows"
                        : "wait for the teacher to choose the plot";
                    break;

                case VrSession.Phase.Failed:
                    stateLabel.text = "not connected";
                    hintLabel.text = s.LastError;
                    break;

                default:
                    stateLabel.text = "not connected";
                    hintLabel.text = s.RequireSession
                        ? "the teacher creates the classroom, students join it"
                        : "solo mode: you can also work without a session";
                    break;
            }

            roleLabel.text = VrSession.LocalRole switch
            {
                VrSession.Role.Teacher => "role: TEACHER",
                VrSession.Role.Student => "role: student",
                _ => s.RequireSession ? "" : "role: solo"
            };
        }
    }
}
