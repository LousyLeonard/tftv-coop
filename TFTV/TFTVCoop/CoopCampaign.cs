using Base.Core;
using Base.Platforms;
using Base.Serialization;
using Base.UI.MessageBox;
using Base.Utils;
using Base.Utils.GameConsole;
using HarmonyLib;
using Newtonsoft.Json;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.Saves;
using PhoenixPoint.Geoscape.Levels;
using System;
using System.Collections.Generic;
using System.IO;
using PhoenixPoint.Common.View.ViewModules;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// The shared campaign, on the game's side. The sync (CoopSync, Net\CoopSyncEngine) holds the lock and moves the
    /// campaign through the repo; this part:
    /// - exports every save of the campaign while this player holds it (coop\outbox\campaign), and asks for a sync;
    /// - hands the campaign back when the holder loads something else or returns to the main menu (closing the game: CoopSync);
    /// - lists the campaign (coop\campaign\campaign.zsav, the repo's latest) in LOAD COOP GAME, and takes it when it is loaded while free;
    /// - warns when the campaign is loaded by someone who doesn't hold it, and keeps Battle Reports for the holder.
    /// The sync says who holds it in coop\campaign\state.json.
    /// </summary>
    internal static class CoopCampaign
    {
        internal class State
        {
            public bool HasCampaign;
            public string GameId;
            public string UserSetName;
            public string IngameTime;
            public string UpdatedBy;
            public string Holder;
            public string HeldSinceUtc;
            public bool HolderIsMe;
        }

        internal class Info
        {
            public string GameId;
            public string SaveName;
            public string UserSetName;
            public string IngameTime;
            public string SavedUtc;
        }

        private static string LocalFolder => Path.Combine(CoopMissionTransfer.CoopFolder, "campaign");
        private static string ExportFolder => Path.Combine(CoopMissionTransfer.CoopFolder, "outbox", "campaign");

        /// <summary>The campaign's save in the game's save folder: a subfolder, which the game's own save scan doesn't read,
        /// so it never clashes with (or, as an autosave, deletes) one of the player's own saves.</summary>
        internal const string SavePath = "coop_campaign/campaign.zsav";

        internal static State Read()
        {
            try
            {
                string path = Path.Combine(LocalFolder, "state.json");
                return File.Exists(path) ? JsonConvert.DeserializeObject<State>(File.ReadAllText(path)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string SaveRoot => GameUtl.GameComponent<PlatformComponent>().Platform.GetPlatformData().GetFilePathRoot();

        private static bool IsCampaign(State state, PPSavegameMetaData save) =>
            state != null && state.HasCampaign && save != null && save.GameId.ToString() == state.GameId
            && (save.Name == null || !save.Name.StartsWith("coop_ticket_"));

        /// <summary>The game loaded is the shared campaign, but someone else holds it (or nobody does).</summary>
        internal static bool LoadedWithoutLock()
        {
            State state = Read();
            PPSavegameMetaData loaded = GameUtl.GameComponent<PhoenixGame>()?.SaveManager?.LatestLoad;
            return IsCampaign(state, loaded) && !state.HolderIsMe && CoopDelegation.PlayingTicketId == null;
        }

        // ------------------------------------------------------------ holder: export saves, hand back

        /// <summary>After every successful save (PhoenixSaveManager.SaveGame).</summary>
        internal static void OnSaved(PPSavegameMetaData save)
        {
            State state = Read();
            if (!IsCampaign(state, save) || !state.HolderIsMe || CoopDelegation.PlayingTicketId != null)
            {
                return;
            }
            Export(save, share: false);
        }

        private static void Export(PPSavegameMetaData save, bool share)
        {
            string source = SaveRoot + "/" + save.Path;
            if (!File.Exists(source))
            {
                TFTVLogger.Always($"[Coop] campaign save {save.Name} not found at {source}; not exported");
                return;
            }
            Directory.CreateDirectory(ExportFolder);
            // the save first, its .json last: the sync sends the pair once the .json says what it is
            string target = Path.Combine(ExportFolder, "campaign.zsav");
            File.Copy(source, target + ".tmp", true);
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Move(target + ".tmp", target);
            Info info = new Info
            {
                GameId = save.GameId.ToString(),
                SaveName = save.Name,
                UserSetName = save.UserSetName ?? save.Name,
                IngameTime = save.IngameTime.dateTime.ToString("yyyy-MM-dd HH:mm"),
                SavedUtc = DateTime.UtcNow.ToString("o"),
            };
            File.WriteAllText(Path.Combine(ExportFolder, "campaign.json"), JsonConvert.SerializeObject(info, Formatting.Indented));
            if (share)
            {
                File.WriteAllText(Path.Combine(ExportFolder, "share"), info.SavedUtc);
                _inCampaign = true; // the sharer holds it from now on
            }
            TFTVLogger.Always($"[Coop] campaign save {save.Name} exported{(share ? " to share" : "")}");
            CoopSync.RequestSync();
        }

        /// <summary>From PhoenixGame.FinishLevelAndLoadGame (via CoopDelegation.OnLoadingSave): leaving the campaign hands it back.</summary>
        internal static void OnLoading(PPSavegameMetaData save)
        {
            State state = Read();
            if (state == null || !state.HasCampaign)
            {
                return;
            }
            if (IsCampaign(state, save))
            {
                // loading the free campaign from LOAD COOP GAME takes it
                if (!state.HolderIsMe && state.Holder == null && IsCampaignEntry(save))
                {
                    _takeTicket = CoopSync.Service.Request(Net.CampaignAction.Take);
                    TFTVLogger.Always("[Coop] loading the free campaign: taking it");
                    _inCampaign = true;
                }
                else if (state.HolderIsMe)
                {
                    CoopSync.Service.CancelHandBack(); // back in the campaign before a hand-back went through
                    _inCampaign = true;
                }
                return;
            }
            _inCampaign = false;
            if (state.HolderIsMe)
            {
                HandBack($"loading {save?.Name}, not the campaign");
            }
        }

        /// <summary>The sync that takes the campaign after loading it free from LOAD COOP GAME (0: none under way).</summary>
        private static long _takeTicket;

        /// <summary>Set while the holder is in the campaign (since loading it), so returning to the main menu hands it back.</summary>
        private static bool _inCampaign;

        /// <summary>From the main menu (HomeScreenView.InitView): leaving the campaign for the menu hands it back.</summary>
        internal static void OnMainMenu()
        {
            if (!_inCampaign)
            {
                return; // e.g. the game has just started
            }
            _inCampaign = false;
            if (Read()?.HolderIsMe == true)
            {
                HandBack("back at the main menu");
            }
        }

        private static void HandBack(string why)
        {
            CoopSync.Service.RequestHandBack();
            TFTVLogger.Always($"[Coop] {why}: handing the campaign back");
        }

        /// <summary>Called on geoscape start: a stale copy of the campaign gets a warning.</summary>
        internal static void OnGeoscapeStart(GeoLevelController level)
        {
            // loading the free campaign takes it in the background (a push to the repo): judge once that has finished
            GameUtl.GameComponent<PhoenixGame>().Timing.Start(WarnIfNotHeldCrt());
        }

        private static IEnumerator<NextUpdate> WarnIfNotHeldCrt()
        {
            long ticket = _takeTicket;
            DateTime until = DateTime.UtcNow.AddSeconds(60);
            while (ticket != 0 && !CoopSync.Service.Done(ticket) && DateTime.UtcNow < until)
            {
                yield return NextUpdate.NextFrame; // real time: the geoscape may be paused
            }
            if (_takeTicket == ticket)
            {
                _takeTicket = 0;
            }
            if (!LoadedWithoutLock())
            {
                yield break;
            }
            State state = Read();
            string who = state.Holder == null ? "Nobody holds it right now: take it by loading it from LOAD COOP GAME on the main menu."
                : $"{state.Holder} holds it right now.";
            GameUtl.GetMessageBox().ShowSimplePrompt(
                "This is the shared coop campaign, but you don't hold it.\n\n" + who +
                "\n\nAnything you do in this copy won't be shared, and Battle Reports are kept for the holder.",
                MessageBoxIcon.Warning, MessageBoxButtons.OK, null);
        }

        // ------------------------------------------------------------ holder: the campaign in LOAD COOP GAME

        /// <summary>Puts the repo's campaign save where the load screen can list it (held by someone else: listed, but locked).</summary>
        internal static IEnumerator<NextUpdate> PrepareForLoadCrt(Dictionary<string, PPSavegameMetaData> allSaves)
        {
            allSaves.Remove(SavePath);
            State state = Read();
            string local = Path.Combine(LocalFolder, "campaign.zsav");
            if (state == null || !state.HasCampaign || !File.Exists(local))
            {
                yield break;
            }
            string target = Path.Combine(SaveRoot, "coop_campaign");
            Directory.CreateDirectory(target);
            File.Copy(local, Path.Combine(target, "campaign.zsav"), true);
            PhoenixSaveManager saves = GameUtl.GameComponent<PhoenixGame>().SaveManager;
            ByRef<SavegameMetaData> meta = new ByRef<SavegameMetaData>();
            TimeSlice slice = new TimeSlice(saves.Serializer.SerializeTimeSlice);
            yield return Timing.Current.Call(saves.Serializer.ReadMetaData(SavePath, meta, slice));
            if (meta.Value is PPSavegameMetaData save)
            {
                allSaves[SavePath] = save; // keyed by path: its own name may match one of the player's saves
            }
            else
            {
                TFTVLogger.Always($"[Coop] the campaign save could not be read from {SavePath}");
            }
        }

        internal static bool IsCampaignEntry(SavegameMetaData save) => save?.Path == SavePath;

        internal static string SlotName()
        {
            State state = Read();
            string who = state == null || state.HolderIsMe ? ""
                : state.Holder == null ? " - free, loading it takes it"
                : $" - held by {state.Holder} since {Since(state.HeldSinceUtc)}";
            return $"COOP CAMPAIGN: {state?.UserSetName} ({state?.IngameTime}){who}";
        }

        private static string Since(string utc) => DateTime.TryParse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime t)
            ? t.ToLocalTime().ToString("ddd HH:mm")
            : "?";

        private const string LockName = "CoopCampaignLock";
        private static Sprite _lockSprite;

        /// <summary>
        /// The campaign's slot in LOAD COOP GAME: no Delete; and while someone else holds it, a padlock in place of Load.
        /// Slots are reused for other saves, so every slot first loses what an earlier call added.
        /// </summary>
        internal static void DecorateSlot(UIModuleSaveGameSlot slot, PPSavegameMetaData data)
        {
            Transform old = slot.LoadGameButton?.transform.parent?.Find(LockName);
            if (old != null)
            {
                UnityEngine.Object.Destroy(old.gameObject);
            }
            if (!IsCampaignEntry(data) || slot.LoadGameButton == null)
            {
                return;
            }
            if (slot.DeleteGameButton != null)
            {
                slot.DeleteGameButton.gameObject.SetActive(false);
            }
            State state = Read();
            if (state == null || state.HolderIsMe || state.Holder == null)
            {
                return;
            }
            slot.LoadGameButton.gameObject.SetActive(false);
            if (_lockSprite == null)
            {
                _lockSprite = Helper.CreateSpriteFromImageFile("coop_lock.png");
            }
            RectTransform button = (RectTransform)slot.LoadGameButton.transform;
            GameObject padlock = new GameObject(LockName, typeof(RectTransform), typeof(Image));
            RectTransform rect = (RectTransform)padlock.transform;
            rect.SetParent(button.parent, false);
            rect.anchorMin = button.anchorMin;
            rect.anchorMax = button.anchorMax;
            rect.pivot = button.pivot;
            rect.anchoredPosition = button.anchoredPosition;
            float side = Mathf.Min(button.rect.width, button.rect.height);
            rect.sizeDelta = new Vector2(side > 0 ? side : 48f, side > 0 ? side : 48f);
            Image image = padlock.GetComponent<Image>();
            image.sprite = _lockSprite;
            image.preserveAspect = true;
            image.color = new Color32(210, 138, 48, 255);
            image.raycastTarget = false;
        }

        // ------------------------------------------------------------ sharing

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_share", Description = "Saves the game now and makes it the shared coop campaign (or replaces it), held by you. Needs COOP SETTINGS set up.")]
            public static void CoopShareCommand(IConsole console)
            {
                try
                {
                    if (!CoopSync.Configured)
                    {
                        console.WriteLine("{0}", "Set up coop first (COOP SETTINGS on the main menu): the campaign is shared through the campaign repo.");
                        return;
                    }
                    PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
                    if (game.CurrentLevel?.GetComponent<GeoLevelController>() == null)
                    {
                        console.WriteLine("{0}", "Load the campaign's geoscape first.");
                        return;
                    }
                    game.Timing.Start(ShareCrt(console));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static IEnumerator<NextUpdate> ShareCrt(IConsole console)
            {
                PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
                yield return Timing.Current.Call(game.SaveManager.SaveWithName("coop_shared", SerializationComponent.DefaultExtension));
                PPSavegameMetaData save = game.SaveManager.LatestSave;
                if (save == null || save.Name != "coop_shared")
                {
                    console.WriteLine("{0}", "The save failed: nothing shared.");
                    yield break;
                }
                Export(save, share: true);
                console.WriteLine("{0}", "Shared: it is being sent now (coop_sync shows the outcome). You hold the campaign until you close the game, load something else or return to the main menu.");
            }
        }
    }

    /// <summary>Every save (manual, quick, auto, named) goes through SaveGame: export the campaign's after it is written.</summary>
    [HarmonyPatch(typeof(PhoenixSaveManager), nameof(PhoenixSaveManager.SaveGame))]
    internal static class PhoenixSaveManager_SaveGame_patch
    {
        public static void Postfix(PPSavegameMetaData metaData, ByRef<bool> success, ref IEnumerator<NextUpdate> __result)
        {
            __result = After(__result, metaData, success);
        }

        private static IEnumerator<NextUpdate> After(IEnumerator<NextUpdate> save, PPSavegameMetaData metaData, ByRef<bool> success)
        {
            while (save.MoveNext())
            {
                yield return save.Current;
            }
            try
            {
                if (success?.Value == true)
                {
                    CoopCampaign.OnSaved(metaData);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
