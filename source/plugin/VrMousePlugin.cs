using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.Mono;
using Common;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;
using Xwvm.Input;

namespace XwvmVrMouse;

[BepInPlugin(PluginId, "XWVM VR Mouse", PluginInfo.Version)]
[BepInProcess("xwvm.exe")]
[DefaultExecutionOrder(-10000)]
public sealed class VrMousePlugin : BaseUnityPlugin, IUIInteractor
{
    public const string PluginId = "jb.xwvm.vrmouse";
    private const float CursorWidth = 28f;
    private const float SurfaceOffset = 0.002f;
    private static readonly FieldInfo CursorCanvasField = AccessTools.Field(typeof(PlayerCameraAssembly), "cursorCanvas");
    private static readonly FieldInfo CursorImageField = AccessTools.Field(typeof(XwvmRewiredInputProvider), "softwareCursorImage");
    private static readonly FieldInfo TriggerInteractionField = AccessTools.Field(typeof(TrackedDevicePhysicsRaycaster), "m_RaycastTriggerInteraction");

    internal static VrMousePlugin Instance;
    private Harmony harmony;
    private PlayerCameraAssembly cameraAssembly;
    private XRUIInputModule uiModule;
    private Canvas originalCursorCanvas;
    private Image originalCursorImage;
    private Canvas cursorCanvas;
    private Image cursorImage;
    private TrackedDevicePhysicsRaycaster physicsRaycaster;
    private bool addedPhysicsRaycaster;
    private bool physicsRaycasterWasEnabled;
    private bool wasInVr;
    private Transform viewFrame;
    private Transform cameraAnchor;
    private Vector3 eyePosition;
    private Quaternion eyeRotation;
    private Ray mouseRay;
    private int mousePointerId = -1;
    private bool hasMouseRay;

    private bool InVr => cameraAssembly != null && cameraAssembly.Mode == CameraMode.VR;
    private bool MouseVisible => originalCursorImage != null && originalCursorImage.isActiveAndEnabled && Application.isFocused;

    private void Awake()
    {
        Instance = this;
        try
        {
            harmony = new Harmony(PluginId);
            harmony.PatchAll(typeof(VrMousePlugin).Assembly);
        }
        catch (Exception error)
        {
            harmony?.UnpatchSelf();
            Instance = null;
            Logger.LogError($"Could not install mouse adapter: {error}");
            enabled = false;
        }
    }

    private void Update()
    {
        PlayerCameraAssembly current = PlayerCameraAssembly.AssemblyInstance;
        if (current != cameraAssembly)
        {
            LeaveVr();
            cameraAssembly = current;
            originalCursorCanvas = current == null ? null : (Canvas)CursorCanvasField.GetValue(current);
            originalCursorImage = null;
            viewFrame = null;
        }
        if (InVr != wasInVr)
        {
            wasInVr = InVr;
            if (!wasInVr)
            {
                LeaveVr();
            }
        }
        if (!InVr)
        {
            return;
        }
        if (originalCursorImage == null && GeneralManager.xwvmInputProvider is XwvmRewiredInputProvider provider)
        {
            originalCursorImage = (Image)CursorImageField.GetValue(provider);
        }
        Camera camera = cameraAssembly.MainCamera;
        // OpenXR can report controllers after the game's initial node scan.
        // Disable their objects directly so their interactors cannot take focus.
        if (cameraAssembly.xRLeftHand != null && cameraAssembly.xRLeftHand.activeSelf)
        {
            cameraAssembly.xRLeftHand.SetActive(false);
        }
        if (cameraAssembly.xRRightHand != null && cameraAssembly.xRRightHand.activeSelf)
        {
            cameraAssembly.xRRightHand.SetActive(false);
        }
        if (uiModule == null)
        {
            uiModule = cameraAssembly.xRUIInputModule;
            uiModule.RegisterInteractor(this);
            uiModule.GetTrackedDeviceModel(this, out TrackedDeviceModel initialModel);
            mousePointerId = initialModel.pointerId;
            uiModule.finalizeRaycastResults += FilterPhysicsBackground;
            // Use Unity's tracked equivalent of the desktop collider raycaster.
            physicsRaycaster = camera.GetComponent<TrackedDevicePhysicsRaycaster>();
            addedPhysicsRaycaster = physicsRaycaster == null;
            if (addedPhysicsRaycaster)
            {
                physicsRaycaster = camera.gameObject.AddComponent<TrackedDevicePhysicsRaycaster>();
                // Match the desktop raycaster's use of global trigger settings.
                TriggerInteractionField.SetValue(physicsRaycaster, QueryTriggerInteraction.UseGlobal);
            }
            physicsRaycasterWasEnabled = physicsRaycaster.enabled;
            PhysicsRaycaster desktopRaycaster = camera.GetComponent<PhysicsRaycaster>();
            physicsRaycaster.eventMask = desktopRaycaster != null ? desktopRaycaster.finalEventMask : camera.cullingMask;
            physicsRaycaster.SetEventCamera(camera);
            physicsRaycaster.enabled = true;
        }
        uiModule.enabled = true;
        uiModule.enableXRInput = true;
        uiModule.enableMouseInput = false;
        cameraAssembly.rewiredStandaloneInputModule.enabled = false;
        originalCursorCanvas.enabled = false;

        Transform anchor = cameraAssembly.anchor == null ? null : cameraAssembly.anchor.transform;
        if (viewFrame == null || anchor != cameraAnchor)
        {
            cameraAnchor = anchor;
            viewFrame = camera.transform.parent;
            eyePosition = camera.transform.localPosition;
            eyeRotation = camera.transform.localRotation;
        }
    }

    // XRUIInputModule calls this through the same interface as XRRayInteractor.
    public void UpdateUIModel(ref TrackedDeviceModel model)
    {
        bool mouseDown = Input.GetMouseButton(0);
        model.raycastPoints.Clear();
        hasMouseRay = false;
        if (InVr && viewFrame != null && MouseVisible)
        {
            Camera camera = cameraAssembly.MainCamera;
            Ray headRay = camera.ScreenPointToRay(Input.mousePosition);
            Vector3 localDirection = camera.transform.InverseTransformDirection(headRay.direction);
            Quaternion fixedRotation = viewFrame.rotation * eyeRotation;
            mouseRay = new Ray(viewFrame.TransformPoint(eyePosition), fixedRotation * localDirection);
            model.raycastPoints.Add(mouseRay.origin);
            model.raycastPoints.Add(mouseRay.GetPoint(camera.farClipPlane));
            hasMouseRay = true;
            model.position = mouseRay.origin;
            model.orientation = Quaternion.LookRotation(mouseRay.direction, fixedRotation * Vector3.up);
            model.select = mouseDown;
            model.scrollDelta = Input.mouseScrollDelta;
        }
        else
        {
            model.select = false;
            model.scrollDelta = Vector2.zero;
        }
        model.interactionType = UIInteractionType.Ray;
        model.raycastLayerMask = -1;
    }

    public bool TryGetUIModel(out TrackedDeviceModel model)
    {
        model = TrackedDeviceModel.invalid;
        bool found = uiModule != null && uiModule.GetTrackedDeviceModel(this, out model);
        return found;
    }

    private void FilterPhysicsBackground(PointerEventData eventData, List<RaycastResult> results)
    {
        if (eventData.pointerId != mousePointerId || !(eventData is TrackedDeviceEventData))
        {
            return;
        }
        // XR object selection targets interactables, not every decorative mesh
        // collider. Keep the same distinction when bridging pointer handlers.
        for (int index = results.Count - 1; index >= 0; index--)
        {
            RaycastResult hit = results[index];
            if (hit.module == physicsRaycaster && ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit.gameObject) == null && ExecuteEvents.GetEventHandler<IPointerDownHandler>(hit.gameObject) == null && ExecuteEvents.GetEventHandler<IPointerEnterHandler>(hit.gameObject) == null)
            {
                results.RemoveAt(index);
            }
        }
    }

    private void LateUpdate()
    {
        TrackedDeviceModel model = TrackedDeviceModel.invalid;
        bool visible = InVr && MouseVisible && hasMouseRay && TryGetUIModel(out model);
        if (!visible)
        {
            if (cursorCanvas != null)
            {
                cursorCanvas.gameObject.SetActive(false);
            }
            return;
        }
        // Use the final hit from Unity's raycasters and result sorting.
        RaycastResult hit = model.currentRaycast;
        EnsureCursor();
        Vector3 point = hit.isValid ? hit.worldPosition : mouseRay.GetPoint(3f);
        Quaternion rotation = viewFrame.rotation * eyeRotation;
        if (hit.isValid && hit.module is TrackedDeviceGraphicRaycaster graphicRaycaster)
        {
            rotation = graphicRaycaster.transform.rotation;
        }
        cursorCanvas.transform.SetPositionAndRotation(point - mouseRay.direction * SurfaceOffset, rotation);
        cursorCanvas.worldCamera = cameraAssembly.MainCamera;
        cursorCanvas.gameObject.layer = originalCursorCanvas.gameObject.layer;
        cursorImage.gameObject.layer = originalCursorCanvas.gameObject.layer;
        cursorImage.sprite = originalCursorImage.sprite;
        cursorImage.color = originalCursorImage.color;
        cursorImage.rectTransform.pivot = originalCursorImage.rectTransform.pivot;
        float distance = Vector3.Distance(mouseRay.origin, point);
        float width = 2f * distance * Mathf.Tan(cameraAssembly.MainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height) * CursorWidth * ConfigurationManager.Configuration.mouseCursorScale;
        Sprite sprite = originalCursorImage.sprite;
        float aspect = sprite != null && sprite.rect.width > 0f ? sprite.rect.height / sprite.rect.width : 1f;
        cursorImage.rectTransform.sizeDelta = new Vector2(width, width * aspect);
        cursorCanvas.gameObject.SetActive(true);
    }

    private void EnsureCursor()
    {
        if (cursorCanvas == null)
        {
            GameObject canvasObject = new GameObject("XWVM XR Mouse Cursor", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(cameraAssembly.transform, false);
            cursorCanvas = canvasObject.GetComponent<Canvas>();
            cursorCanvas.renderMode = RenderMode.WorldSpace;
            cursorCanvas.overrideSorting = true;
            cursorCanvas.sortingOrder = 32760;
            cursorCanvas.sortingLayerID = originalCursorCanvas.sortingLayerID;
            GameObject imageObject = new GameObject("Cursor", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            imageObject.transform.SetParent(canvasObject.transform, false);
            cursorImage = imageObject.GetComponent<Image>();
            cursorImage.raycastTarget = false;
        }
    }

    private void LeaveVr()
    {
        if (uiModule != null)
        {
            uiModule.finalizeRaycastResults -= FilterPhysicsBackground;
            uiModule.UnregisterInteractor(this);
            uiModule = null;
        }
        if (physicsRaycaster != null)
        {
            if (addedPhysicsRaycaster)
            {
                Destroy(physicsRaycaster);
            }
            else
            {
                physicsRaycaster.enabled = physicsRaycasterWasEnabled;
            }
            physicsRaycaster = null;
        }
        if (cursorCanvas != null)
        {
            Destroy(cursorCanvas.gameObject);
            cursorCanvas = null;
            cursorImage = null;
        }
        viewFrame = null;
        mousePointerId = -1;
        hasMouseRay = false;
    }

    private void OnDestroy()
    {
        LeaveVr();
        harmony?.UnpatchSelf();
        Instance = null;
    }

    [HarmonyPatch(typeof(PlayerCameraAssembly), "SetVRHandControlsEnabled")]
    private static class HandControlsPatch
    {
        private static void Prefix(ref bool enabled, ref bool ___allowVRHandControls)
        {
            enabled = false;
            ___allowVRHandControls = false;
        }

        private static void Postfix(PlayerCameraAssembly __instance)
        {
            // The original method only visits hands already in XRNodeState.
            __instance.xRLeftHand?.SetActive(false);
            __instance.xRRightHand?.SetActive(false);
        }
    }

    [HarmonyPatch(typeof(UIInputModule), "ProcessPointerState")]
    private static class DesktopPointerPatch
    {
        private static bool Prefix(UIInputModule __instance)
        {
            // A second, native 2D click would deselect tracked UI text fields.
            return Instance == null || !Instance.InVr || !ReferenceEquals(__instance, Instance.uiModule);
        }
    }

    [HarmonyPatch(typeof(UIInputModule), "ProcessTrackedDevice")]
    private static class MouseUpdatePatch
    {
        private static void Prefix(UIInputModule __instance, ref TrackedDeviceModel deviceState, ref bool force)
        {
            // The SDK skips unchanged tracked devices. A stationary mouse still
            // needs hover/drag updates when the UI or the tracked head moves.
            if (Instance != null && Instance.InVr && ReferenceEquals(__instance, Instance.uiModule) && deviceState.pointerId == Instance.mousePointerId)
            {
                force = true;
            }
        }
    }
}
