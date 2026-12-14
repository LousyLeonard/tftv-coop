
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
        private static readonly Color Panel = new Color(0.05f, 0.08f, 0.11f, 0.98f);
        private static readonly Color Field = new Color(0.12f, 0.17f, 0.22f, 1f);
        private static readonly Color ButtonColor = new Color(0.16f, 0.23f, 0.29f, 1f);
        private static readonly Color Accent = new Color32(210, 138, 48, 255);
        private static readonly Color Muted = new Color(1f, 1f, 1f, 0.6f);
        private static readonly Color Good = new Color(0.45f, 0.85f, 0.5f, 1f);
        private static readonly Color Bad = new Color(1f, 0.45f, 0.4f, 1f);

        private static GameObject _root;

        /// <summary>Opens the screen over the canvas that anchor (a main-menu button) is on.</summary>
        internal static void Open(Component anchor)
        {
            if (_root != null)
            {
                return;
            }
            Canvas canvas = anchor.GetComponentInParent<Canvas>()?.rootCanvas;
            Font font = anchor.GetComponentsInChildren<Text>(true).Select(t => t.font).FirstOrDefault(f => f != null)
                ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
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
            private Font _font;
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
            private readonly List<Behaviour> _disabledHotkeys = new List<Behaviour>();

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
                _font = font;
                RectTransform root = (RectTransform)transform;
                Stretch(root);

                // drawn above the menu, and it takes the clicks
                Canvas canvas = gameObject.AddComponent<Canvas>();
                canvas.overrideSorting = true;
                canvas.sortingOrder = 30000;
                gameObject.AddComponent<GraphicRaycaster>();
                Image shade = gameObject.AddComponent<Image>();
                shade.color = new Color(0f, 0f, 0f, 0.75f);

                // the main menu's own hotkeys would react to typing
                foreach (Behaviour hotkey in rootCanvas.GetComponentsInChildren<Behaviour>(true).Where(b => b is PhoenixPoint.Common.View.ViewControllers.HotkeyController && b.enabled))
                {
                    hotkey.enabled = false;
                    _disabledHotkeys.Add(hotkey);
                }

                RectTransform panel = Box("Panel", root, Panel);
                panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f);
                panel.sizeDelta = new Vector2(1500f, 1180f);
                Outline outline = panel.gameObject.AddComponent<Outline>();
                outline.effectColor = new Color(Accent.r, Accent.g, Accent.b, 0.6f);
                outline.effectDistance = new Vector2(2f, -2f);
                VerticalLayoutGroup column = panel.gameObject.AddComponent<VerticalLayoutGroup>();
                column.padding = new RectOffset(56, 56, 40, 40);
                column.spacing = 12f;
                column.childControlHeight = true;
                column.childControlWidth = true;
                column.childForceExpandHeight = false;
                column.childForceExpandWidth = true;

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

                LayoutElement gap = new GameObject("Gap", typeof(RectTransform)).AddComponent<LayoutElement>();
                gap.transform.SetParent(panel, false);
                gap.flexibleHeight = 1f;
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
                foreach (Behaviour hotkey in _disabledHotkeys)
                {
                    if (hotkey != null)
                    {
                        hotkey.enabled = true;
                    }
                }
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

            // ------------------------------------------------------------ building blocks

            private static void Stretch(RectTransform rect)
            {
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
            }

            private static RectTransform Box(string name, Transform parent, Color color)
            {
                GameObject box = new GameObject(name, typeof(RectTransform), typeof(Image));
                box.transform.SetParent(parent, false);
                box.GetComponent<Image>().color = color;
                return (RectTransform)box.transform;
            }

            private Text Label(Transform parent, string text, int size, Color color, FontStyle style, float height)
            {
                GameObject go = new GameObject("Label", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
                go.transform.SetParent(parent, false);
                go.GetComponent<LayoutElement>().minHeight = height;
                Text label = go.GetComponent<Text>();
                label.font = _font;
                label.fontSize = size;
                label.fontStyle = style;
                label.color = color;
                label.text = text;
                label.supportRichText = false;
                label.horizontalOverflow = HorizontalWrapMode.Wrap;
                label.verticalOverflow = VerticalWrapMode.Overflow;
                label.alignment = TextAnchor.MiddleLeft;
                label.raycastTarget = false;
                return label;
            }

            private InputField Input(Transform parent, string value, string placeholder)
            {
                RectTransform box = Box("Input", parent, Field);
                box.gameObject.AddComponent<LayoutElement>().minHeight = 64f;
                Text text = Label(box, "", 30, Color.white, FontStyle.Normal, 0f);
                Text hint = Label(box, placeholder, 28, new Color(1f, 1f, 1f, 0.3f), FontStyle.Italic, 0f);
                foreach (Text t in new[] { text, hint })
                {
                    RectTransform rect = (RectTransform)t.transform;
                    Stretch(rect);
                    rect.offsetMin = new Vector2(18f, 4f);
                    rect.offsetMax = new Vector2(-18f, -4f);
                    t.horizontalOverflow = HorizontalWrapMode.Overflow;
                    Destroy(t.GetComponent<LayoutElement>());
                }
                InputField input = box.gameObject.AddComponent<InputField>();
                input.textComponent = text;
                input.placeholder = hint;
                input.targetGraphic = box.GetComponent<Image>();
                input.lineType = InputField.LineType.SingleLine;
                input.caretColor = Accent;
                input.customCaretColor = true;
                input.selectionColor = new Color(Accent.r, Accent.g, Accent.b, 0.4f);
                input.text = value;
                return input;
            }

            private RectTransform Row(Transform parent)
            {
                GameObject row = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                row.transform.SetParent(parent, false);
                row.GetComponent<LayoutElement>().minHeight = 70f;
                HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
                layout.spacing = 14f;
                layout.childControlWidth = true;
                layout.childControlHeight = true;
                layout.childForceExpandWidth = true;
                layout.childForceExpandHeight = true;
                return (RectTransform)row.transform;
            }

            private Button Button(Transform parent, string text, Action onClick, bool primary = false, float width = 0f)
            {
                RectTransform box = Box(text, parent, Color.white);
                LayoutElement element = box.gameObject.AddComponent<LayoutElement>();
                element.minHeight = 70f;
                if (width > 0f)
                {
                    element.minWidth = width;
                    element.preferredWidth = width;
                }
                Button button = box.gameObject.AddComponent<Button>();
                button.targetGraphic = box.GetComponent<Image>();
                Color normal = primary ? Accent : ButtonColor;
                ColorBlock colors = button.colors;
                colors.normalColor = normal;
                colors.highlightedColor = Color.Lerp(normal, Color.white, 0.25f);
                colors.pressedColor = Color.Lerp(normal, Color.black, 0.25f);
                colors.selectedColor = normal;
                colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.35f);
                colors.colorMultiplier = 1f;
                button.colors = colors;
                button.onClick.AddListener(() =>
                {
                    try
                    {
                        onClick();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                });
                Text label = Label(box, text, 30, primary ? Color.black : Color.white, FontStyle.Bold, 0f);
                label.alignment = TextAnchor.MiddleCenter;
                Stretch((RectTransform)label.transform);
                Destroy(label.GetComponent<LayoutElement>());
                return button;
            }
        }
    }
}
