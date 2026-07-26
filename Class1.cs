using System;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace NuclearOption.CockpitRollInertia
{
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> Strength;
        internal static ConfigEntry<float> SmoothTime;
        internal static ConfigEntry<float> MaxOffsetDeg;
        internal static ConfigEntry<bool> ApplyWithTrackIR;

        private Harmony _harmony;

        private void Awake()
        {
            Enabled = Config.Bind("Cockpit Roll Inertia", "Enabled", true, "");
            Strength = Config.Bind("Cockpit Roll Inertia", "Strength", 1.0f, "");
            SmoothTime = Config.Bind("Cockpit Roll Inertia", "SmoothTime", 0.18f, "");
            MaxOffsetDeg = Config.Bind("Cockpit Roll Inertia", "MaxOffsetDeg", 18.0f, "");
            ApplyWithTrackIR = Config.Bind("Cockpit Roll Inertia", "ApplyWithTrackIR", false, "");

            _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
            _harmony.PatchAll();
        }

        private void OnDestroy()
        {
            try { _harmony?.UnpatchSelf(); } catch { }
        }
    }

    internal static class MyPluginInfo
    {
        public const string PLUGIN_GUID = "com.jayth.nuclearoption.cockpitrollinertia";
        public const string PLUGIN_NAME = "Cockpit Roll Inertia";
        public const string PLUGIN_VERSION = "1.0.1";
    }

    internal sealed class RollData
    {
        public bool Initialized;
        public float SmoothedRollDeg;
        public float RollVelDeg;
        public int LastFrame;
    }

    [HarmonyPatch(typeof(CameraCockpitState), nameof(CameraCockpitState.LeaveState))]
    internal static class CameraCockpitState_LeaveState_Patch
    {
        private static void Postfix(CameraCockpitState __instance)
        {
            CameraCockpitState_UpdateState_Patch.Reset(__instance);
        }
    }

    [HarmonyPatch(typeof(CameraCockpitState), nameof(CameraCockpitState.UpdateState))]
    internal static class CameraCockpitState_UpdateState_Patch
    {
        private static readonly ConditionalWeakTable<CameraCockpitState, RollData> DataTable =
            new ConditionalWeakTable<CameraCockpitState, RollData>();

        internal static void Reset(CameraCockpitState state)
        {
            RollData data;
            if (!DataTable.TryGetValue(state, out data))
                return;

            data.Initialized = false;
            data.SmoothedRollDeg = 0f;
            data.RollVelDeg = 0f;
            data.LastFrame = -1;
        }

        private static void Postfix(CameraCockpitState __instance, CameraStateManager cam)
        {
            if (cam == null) return;
            if (!Plugin.Enabled.Value) return;
            if (PlayerSettings.useTrackIR && !Plugin.ApplyWithTrackIR.Value) return;

            // Critical fix:
            // vanilla can switch out of cockpit in the middle of UpdateState,
            // then this postfix still runs afterward.
            if (cam.currentState != __instance) return;
            if (CameraStateManager.cameraMode != CameraMode.cockpit) return;

            Aircraft aircraft = null;
            try
            {
                var f = AccessTools.Field(typeof(CameraCockpitState), "aircraft");
                aircraft = f?.GetValue(__instance) as Aircraft;
            }
            catch { }

            if (aircraft == null) return;
            if (aircraft.transform == null) return;
            if (aircraft.disabled) return;

            float dt = Time.unscaledDeltaTime;
            if (dt <= 0f) dt = Time.deltaTime;
            if (dt <= 0f) dt = 0.0166667f;

            var data = DataTable.GetOrCreateValue(__instance);

            int frame = Time.frameCount;
            if (data.LastFrame == frame) return;
            data.LastFrame = frame;

            float actualRollDeg = ComputeBankAngleDeg(aircraft.transform);

            if (!data.Initialized)
            {
                data.Initialized = true;
                data.SmoothedRollDeg = actualRollDeg;
                data.RollVelDeg = 0f;
            }

            float smoothTime = Mathf.Max(0.0001f, Plugin.SmoothTime.Value);
            data.SmoothedRollDeg = Mathf.SmoothDampAngle(
                data.SmoothedRollDeg,
                actualRollDeg,
                ref data.RollVelDeg,
                smoothTime,
                Mathf.Infinity,
                dt
            );

            float strength = Mathf.Clamp01(Plugin.Strength.Value);
            float maxOffset = Mathf.Max(0f, Plugin.MaxOffsetDeg.Value);

            float offsetDeg = Mathf.DeltaAngle(actualRollDeg, data.SmoothedRollDeg) * strength;
            offsetDeg = Mathf.Clamp(offsetDeg, -maxOffset, maxOffset);

            cam.transform.localRotation =
                cam.transform.localRotation * Quaternion.AngleAxis(offsetDeg, Vector3.forward);
        }

        private static float ComputeBankAngleDeg(Transform t)
        {
            Vector3 fwd = t.forward;
            Vector3 up = t.up;

            Vector3 projWorldUp = Vector3.ProjectOnPlane(Vector3.up, fwd);
            Vector3 projAircraftUp = Vector3.ProjectOnPlane(up, fwd);

            if (projWorldUp.sqrMagnitude < 1e-6f || projAircraftUp.sqrMagnitude < 1e-6f)
            {
                float z = t.eulerAngles.z;
                return (z <= 180f) ? z : (z - 360f);
            }

            projWorldUp.Normalize();
            projAircraftUp.Normalize();

            return Vector3.SignedAngle(projWorldUp, projAircraftUp, fwd);
        }
    }
}