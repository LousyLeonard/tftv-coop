using HarmonyLib;
using I2.Loc;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewStates;
using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// A DELEGATE button on the squad deployment screen, above the launch button. It launches the mission the
    /// same way the launch button does (including the tired-soldiers prompt), but delegated by the snapshot route.
    /// Hooked from TFTV's UIStateRosterDeployment EnterState / ExitState patches.
    /// </summary>
    internal static class CoopDelegateButton
    {
        private static PhoenixGeneralButton _button;
        private static PhoenixGeneralButton _hookedDeployButton;
        private static UIStateRosterDeployment _state;

        private static readonly MethodInfo OnDeploySquadMethod = AccessTools.Method(typeof(UIStateRosterDeployment), "OnDeploySquad");

        /// <summary>Called from TFTV's UIStateRosterDeployment.EnterState patch (TFTVBackgrounds).</summary>
        internal static void OnEnter(UIStateRosterDeployment state, UIModuleDeploymentMissionBriefing briefing)
        {
            _state = state;
            CoopDelegation.DisarmButton();
            GeoMission mission = state.Mission;
            PhoenixGeneralButton deploy = briefing.DeployButton;

            if (_hookedDeployButton != deploy)
            {
                // the plain launch button cancels a delegation armed here whose prompt was cancelled
                deploy.PointerClicked += CoopDelegation.DisarmButton;
                _hookedDeployButton = deploy;
            }

            if (_button == null)
            {
                _button = UnityEngine.Object.Instantiate(deploy, deploy.transform.parent);
                _button.name = "CoopDelegateButton";
                _button.PointerClicked = OnClicked; // click handlers aren't copied by Instantiate
                // The launch button's controller hotkey (glyph, and it resets the label) belongs to the original only.
                foreach (HotkeyController hotkey in _button.GetComponentsInChildren<HotkeyController>(true))
                {
                    if (hotkey.HotkeyIcon != null) hotkey.HotkeyIcon.gameObject.SetActive(false);
                    if (hotkey.HotkeyText != null) hotkey.HotkeyText.gameObject.SetActive(false);
                    hotkey.enabled = false;
                    UnityEngine.Object.Destroy(hotkey);
                }
                foreach (Localize localize in _button.GetComponentsInChildren<Localize>(true))
                {
                    localize.enabled = false;
                }
                foreach (Text text in _button.GetComponentsInChildren<Text>(true))
                {
                    if (text.gameObject.activeSelf)
                    {
                        text.text = "DELEGATE";
                    }
                }
                // the parent lays its buttons out in order: DELEGATE goes below the launch button
                _button.transform.SetSiblingIndex(deploy.transform.GetSiblingIndex() + 1);
            }

            _button.gameObject.SetActive(mission != null && CoopDelegation.CanDelegate(mission));
        }

        /// <summary>Called from TFTV's UIStateRosterDeployment.ExitState patch (TFTVUI/Geoscape/MissionDeployment).</summary>
        internal static void OnExit()
        {
            _state = null;
            if (_button != null)
            {
                _button.gameObject.SetActive(false);
            }
        }

        private static void OnClicked()
        {
            try
            {
                if (_state == null)
                {
                    return;
                }
                CoopDelegation.Arm(CoopDelegation.Snapshot, _state.Mission);
                OnDeploySquadMethod.Invoke(_state, null);
            }
            catch (Exception e)
            {
                CoopDelegation.Disarm();
                TFTVLogger.Error(e);
            }
        }
    }
}
