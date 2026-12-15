
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TFTV.TFTVCoop.Net;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// COOP SETTINGS on the main menu: this player's name, the campaign repo, their SSH key (copy, replace), a connection
    /// test; and the shared campaign: who holds it, Sync now, Hand back, Take over, Free lock.
    /// Plain uGUI drawn over the menu, in the menu's own font. Git and ssh-keygen run on worker threads; Update shows results.
    /// </summary>
    internal static class CoopSettingsScreen
    {
        private static readonly Color Accent = CoopUi.Accent;
        private static readonly Color Muted = CoopUi.Muted;
        private static readonly Color Good = CoopUi.Good;
        private static readonly Color Bad = CoopUi.Bad;

        private static GameObject _root;

        /// <summary>Opens the screen over the canvas that anchor (a main-menu button) is on.</summary>
        internal static void Open(Component anchor)
        {
            if (_root != null)
            {
                return;
            }
            Canvas canvas = anchor.GetComponentInParent<Canvas>()?.rootCanvas;
            Font font = CoopUi.FontOf(anchor);
            if (canvas == null)
            {
                TFTVLogger.Always("[Coop] COOP SETTINGS: no canvas to draw on");
                return;
            }
            _root = new GameObject("CoopSettingsScreen", typeof(RectTransform));
            _root.transform.SetParent(canvas.transform, false);
            _root.AddComponent<Screen>().Build(font, canvas);
        }

        private class Screen : MonoBehaviour
        {
            private CoopUi _ui;
            private InputField _name;
            private InputField _repo;
            private Text _key;
            private Text _message;
            private Text _campaign;
            private Text _lastSync;
            private Button _handBack;
            private Button _takeOver;
            private Button _freeLock;
            private readonly List<Button> _workButtons = new List<Button>();
            private List<Behaviour> _disabledHotkeys = new List<Behaviour>();

            // set by worker threads, shown by Update
            private volatile string _pendingMessage;
            private volatile bool _pendingOk;
            private volatile bool _working;
            private volatile bool _keyChanged;

            private string _confirming; // "takeover" or "break" while its button asks to be pressed again
            private float _confirmUntil;
            private float _nextRefresh;

            internal void Build(Font font, Canvas rootCanvas)
            {
                _ui = new CoopUi(font);
                RectTransform root = (RectTransform)transform;
                // drawn above the menu, and it takes the clicks; the main menu's own hotkeys would react to typing
                _disabledHotkeys = CoopUi.Overlay(root, rootCanvas);
                RectTransform panel = CoopUi.MainPanel(root, new Vector2(1500f, 1180f));

                Label(panel, "COOP SETTINGS", 52, Accent, FontStyle.Bold, 70f);
                Label(panel, "This player, and the campaign repo the group shares (tickets, battle reports and the campaign go through it).", 28, Muted, FontStyle.Normal, 40f);

                CoopNetSettings settings = CoopSync.Service.Settings;
                Label(panel, "YOUR NAME", 28, Muted, FontStyle.Bold, 36f);
                _name = Input(panel, settings.PlayerName ?? "", "Shown to the other players");
                Label(panel, "CAMPAIGN REPO", 28, Muted, FontStyle.Bold, 36f);
                _repo = Input(panel, settings.RepoUrl ?? "", "e.g. git@github.com:owner/our-campaign.git (from the campaign owner)");

                Label(panel, "YOUR PUBLIC KEY  (send it to the campaign owner, who adds it to the repo as a deploy key with write access)", 28, Muted, FontStyle.Bold, 72f);
                _key = Label(panel, "", 22, Color.white, FontStyle.Normal, 60f);
                RectTransform keyRow = Row(panel);
                Work(Button(keyRow, "COPY KEY", CopyKey));
                Work(Button(keyRow, "NEW KEY", NewKey));
                Work(Button(keyRow, "TEST CONNECTION", Test));
                Work(Button(keyRow, "SAVE", Save, primary: true));
                _message = Label(panel, "", 28, Muted, FontStyle.Normal, 76f);

                Label(panel, "CAMPAIGN", 34, Accent, FontStyle.Bold, 48f);
                _campaign = Label(panel, "", 30, Color.white, FontStyle.Normal, 42f);
                _lastSync = Label(panel, "", 26, Muted, FontStyle.Normal, 64f);
                RectTransform campaignRow = Row(panel);
                Button(campaignRow, "SYNC NOW", () => { CoopSync.RequestSync(); Say("Syncing...", true); });
                _handBack = Button(campaignRow, "HAND BACK", () => Campaign(CampaignAction.HandBack, "Handing the campaign back..."));
                _takeOver = Button(campaignRow, "TAKE OVER", () => Confirm("takeover", _takeOver, CampaignAction.TakeOver, "Taking the campaign over..."));
                _freeLock = Button(campaignRow, "FREE LOCK", () => Confirm("break", _freeLock, CampaignAction.Break, "Freeing the campaign..."));

                CoopUi.Gap(panel);
                RectTransform closeRow = Row(panel);
                closeRow.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleRight;
                closeRow.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth = false;
                Button(closeRow, "CLOSE", Close, width: 300f);

                ShowKey();
                if (CoopGit.PublicKey == null)
                {
                    RunWork(() =>
                    {
                        CoopGit.EnsureKey(CoopSync.Service.Settings);
                        _keyChanged = true;
                        return null;
                    });
                }
                Refresh();
            }

            // ------------------------------------------------------------ actions

            private void CopyKey()
            {
                string key = CoopGit.PublicKey;
                if (key == null)
                {
                    Say("No key yet: it is being made.", false);
                    return;
                }
                GUIUtility.systemCopyBuffer = key;
                Say("Key copied: paste it to the campaign owner.", true);
            }

            private void NewKey()
            {
                RunWork(() =>
                {
                    CoopGit.ReplaceKey(CoopSync.Service.Settings);
                    _keyChanged = true;
                    return "New key made (the old one is kept as a backup): send it to the campaign owner.";
                });
            }

            private CoopNetSettings FromFields()
            {
                CoopNetSettings settings = CoopSync.Service.Settings.Copy();
                settings.PlayerName = _name.text.Trim();
                settings.RepoUrl = _repo.text.Trim();
                return settings;
            }

            private void Test()
            {
                CoopNetSettings settings = FromFields();
                Say("Testing the connection...", true);
                RunWork(() =>
                {
                    if (CoopNetSettings.NeedsSsh(settings.RepoUrl))
                    {
                        CoopGit.EnsureKey(settings);
                    }
                    bool ok = CoopGit.TestConnection(settings, out string message);
                    _pendingOk = ok;
                    return message;
                });
            }

            private void Save()
            {
                CoopNetSettings settings = FromFields();
                if (settings.PlayerName.Length == 0 || settings.RepoUrl.Length == 0)
                {
                    Say("Enter your name and the campaign repo.", false);
                    return;
                }
                CoopSync.SaveSettings(settings);
                Say("Saved. Syncing with the repo...", true);
                Refresh();
            }

            private void Campaign(CampaignAction action, string saying)
            {
                if (!CoopSync.Configured)
                {
                    Say("Set up and save the campaign repo first.", false);
                    return;
                }
                CoopSync.Service.Request(action);
                Say(saying, true);
            }

            /// <summary>Take over and Free lock act on someone else's hold: the first press asks for a second.</summary>
            private void Confirm(string what, Button button, CampaignAction action, string saying)
            {
                if (_confirming == what && Time.unscaledTime < _confirmUntil)
                {
                    _confirming = null;
                    Campaign(action, saying);
                    return;
                }
                _confirming = what;
                _confirmUntil = Time.unscaledTime + 5f;
                button.GetComponentInChildren<Text>().text = "PRESS AGAIN";
                CampaignState state = CoopSync.Service.Campaign;
                string holder = state?.Holder ?? "the holder";
                Say(action == CampaignAction.TakeOver
                    ? $"Take the campaign from {holder}? You get their last sent save; what they played since is lost. Press again to confirm."
                    : $"Free the campaign without taking it? {holder}'s later saves won't be sent. Press again to confirm.", false);
            }

            private void Close()
            {
                CoopUi.Restore(_disabledHotkeys);
                _root = null;
                Destroy(gameObject);
            }

            private void RunWork(Func<string> work)
            {
                if (_working)
                {
                    return;
                }
                _working = true;
                _pendingOk = true;
                new Thread(() =>
                {
                    try
                    {
                        string message = work();
                        if (message != null)
                        {
                            _pendingMessage = message;
                        }
                    }
                    catch (Exception e)
                    {
                        _pendingOk = false;
                        _pendingMessage = e.Message;
                    }
                    _working = false;
                }) { IsBackground = true, Name = "tftv-coop settings" }.Start();
            }

            // ------------------------------------------------------------ showing state

            private void Update()
            {
                try
                {
                    if (_pendingMessage != null)
                    {
                        Say(_pendingMessage, _pendingOk);
                        _pendingMessage = null;
                    }
                    if (_keyChanged)
                    {
                        _keyChanged = false;
                        ShowKey();
                    }
                    foreach (Button button in _workButtons)
                    {
                        button.interactable = !_working;
                    }
                    if (_confirming != null && Time.unscaledTime >= _confirmUntil)
                    {
                        _confirming = null;
                    }
                    if (Time.unscaledTime >= _nextRefresh)
                    {
                        Refresh();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Close();
                }
            }

            private void Refresh()
            {
                _nextRefresh = Time.unscaledTime + 0.5f;
                CoopSyncService service = CoopSync.Service;
                CampaignState state = service.Campaign;
                if (state == null)
                {
                    CoopCampaign.State local = CoopCampaign.Read();
                    if (local != null)
                    {
                        state = new CampaignState
                        {
                            HasCampaign = local.HasCampaign, UserSetName = local.UserSetName, IngameTime = local.IngameTime,
                            Holder = local.Holder, HolderIsMe = local.HolderIsMe, HeldSinceUtc = local.HeldSinceUtc,
                        };
                    }
                }
                bool configured = service.Settings.Configured;
                _campaign.text = !configured ? "Not set up yet: enter your name and the campaign repo, then SAVE."
                    : state == null ? "Not synced yet."
                    : !state.HasCampaign ? "No campaign shared yet: load the campaign and type coop_share in the console."
                    : $"{state.UserSetName} ({state.IngameTime}): "
                        + (state.HolderIsMe ? "you hold it" : state.Holder == null ? "free" : $"held by {state.Holder} since {CoopSyncEngine.Local(state.HeldSinceUtc)}")
                        + (service.HandBackPending ? " (handing back...)" : "");
                CoopSyncEngine.Outcome last = service.LastOutcome;
                string described = CoopSync.Describe();
                _lastSync.text = !configured ? "" : last == null ? "Last sync: " + described
                    : $"Last sync: {described}{(last.Ok ? "" : " - " + last.Message)}";
                _lastSync.color = last != null && !last.Ok ? Bad : Muted;
                bool someoneElse = configured && state != null && state.HasCampaign && state.Holder != null && !state.HolderIsMe;
                _handBack.interactable = configured && state != null && state.HolderIsMe;
                _takeOver.interactable = configured && state != null && state.HasCampaign && !state.HolderIsMe;
                _freeLock.interactable = someoneElse;
                if (_confirming != "takeover") _takeOver.GetComponentInChildren<Text>().text = "TAKE OVER";
                if (_confirming != "break") _freeLock.GetComponentInChildren<Text>().text = "FREE LOCK";
            }

            private void ShowKey()
            {
                string key = CoopGit.PublicKey;
                _key.text = key ?? "(making a key...)";
            }

            private void Say(string message, bool ok)
            {
                _message.text = message;
                _message.color = ok ? Good : Bad;
            }

            private void Work(Button button) => _workButtons.Add(button);

            // ------------------------------------------------------------ building blocks (CoopUi)

            private Text Label(Transform parent, string text, int size, Color color, FontStyle style, float height) => _ui.Label(parent, text, size, color, style, height);

            private InputField Input(Transform parent, string value, string placeholder) => _ui.Input(parent, value, placeholder);

            private RectTransform Row(Transform parent) => _ui.Row(parent);

            private Button Button(Transform parent, string text, Action onClick, bool primary = false, float width = 0f) => _ui.Button(parent, text, onClick, primary, width);
        }
    }
}
