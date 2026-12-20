using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Unity.Mono;
using Common;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;
using Xwvm.Cockpit.CockpitInteractables;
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
    private const float DefaultCursorDistance = 3f;
    private const float MinCursorDistance = 0.25f;
    private const float SwitchAssistRadius = 0.008f;
    private const float SwitchAssistMaxDistance = 2.5f;
    private const float CockpitHoverScale = 1.25f;
    private const int CursorRenderQueue = 3100;
    private static readonly Color CockpitHoverColor = new Color(0.45f, 1f, 0.55f, 1f);
    private static readonly FieldInfo CursorCanvasField = AccessTools.Field(typeof(PlayerCameraAssembly), "cursorCanvas");
    private static readonly FieldInfo CursorImageField = AccessTools.Field(typeof(XwvmRewiredInputProvider), "softwareCursorImage");
    private static readonly FieldInfo TriggerInteractionField = AccessTools.Field(typeof(TrackedDevicePhysicsRaycaster), "m_RaycastTriggerInteraction");

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    internal static VrMousePlugin Instance;
    private Harmony harmony;
    private PlayerCameraAssembly cameraAssembly;
    private XRUIInputModule uiModule;
    private Canvas originalCursorCanvas;
    private Image originalCursorImage;
    private Canvas cursorCanvas;
    private Image cursorImage;
    private Material cursorMaterial;
    private Canvas fileBrowserCanvas;
    private CanvasScaler fileBrowserScaler;
    private GraphicRaycaster fileBrowserGraphicRaycaster;
    private TrackedDeviceGraphicRaycaster fileBrowserTrackedRaycaster;
    private bool addedFileBrowserTrackedRaycaster;
    private bool fileBrowserAdapted;
    private RenderMode fileBrowserOriginalRenderMode;
    private Camera fileBrowserOriginalWorldCamera;
    private int fileBrowserOriginalSortingLayerId;
    private int fileBrowserOriginalSortingOrder;
    private bool fileBrowserOriginalScalerEnabled;
    private bool fileBrowserOriginalRaycasterEnabled;
    private Vector2 fileBrowserOriginalSize;
    private Vector3 fileBrowserOriginalScale;
    private MeshRenderer bullseyeDot;
    private Mesh dotMesh;
    private Material dotMaterial;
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
    private float fallbackCursorDistance = DefaultCursorDistance;
    private float backgroundHitDistance;
    private bool hasBackgroundHit;
    private readonly RaycastHit[] assistHits = new RaycastHit[32];
    private bool wasMouseVisible;
    private bool hasSavedCursor;
    private NativePoint savedOsCursor;
    private Vector3 savedScreenPosition;
    private bool useSavedScreenPositionOnce;
    private bool centerCursorOnShow;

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
        if (viewFrame == null || viewFrame != camera.transform.parent || anchor != cameraAnchor)
        {
            cameraAnchor = anchor;
            viewFrame = camera.transform.parent;
            eyePosition = camera.transform.localPosition;
            eyeRotation = camera.transform.localRotation;
            fallbackCursorDistance = DefaultCursorDistance;
            hasBackgroundHit = false;
            hasSavedCursor = false;
            useSavedScreenPositionOnce = false;
            if (fileBrowserAdapted && fileBrowserCanvas != null && SimpleFileBrowser.FileBrowser.IsOpen)
            {
                PositionFileBrowserCanvas((RectTransform)fileBrowserCanvas.transform);
            }
        }
    }

    private void SyncSavedCursorPosition()
    {
        bool menuOpen = cameraAssembly != null && cameraAssembly.AnyMenuOpen();
        if (menuOpen)
        {
            hasSavedCursor = false;
            useSavedScreenPositionOnce = false;
        }
        bool mouseVisible = InVr && MouseVisible;
        if (mouseVisible)
        {
            if (!wasMouseVisible)
            {
                if (hasSavedCursor && !menuOpen && Cursor.lockState == CursorLockMode.None)
                {
                    SetCursorPos(savedOsCursor.X, savedOsCursor.Y);
                    useSavedScreenPositionOnce = true;
                }
            }
            else if (!menuOpen && !useSavedScreenPositionOnce && Cursor.lockState == CursorLockMode.None && GetCursorPos(out NativePoint currentPoint))
            {
                savedOsCursor = currentPoint;
                savedScreenPosition = Input.mousePosition;
                hasSavedCursor = true;
            }
        }
        else
        {
            useSavedScreenPositionOnce = false;
        }
        wasMouseVisible = mouseVisible;
    }

    // XRUIInputModule calls this through the same interface as XRRayInteractor.
    public void UpdateUIModel(ref TrackedDeviceModel model)
    {
        SyncSavedCursorPosition();
        bool mouseDown = Input.GetMouseButton(0);
        model.raycastPoints.Clear();
        hasMouseRay = false;
        if (InVr && viewFrame != null && MouseVisible)
        {
            Camera camera = cameraAssembly.MainCamera;
            Vector3 screenPos = useSavedScreenPositionOnce ? savedScreenPosition : Input.mousePosition;
            if (centerCursorOnShow && Cursor.lockState != CursorLockMode.Locked && CenterWindowCursor())
            {
                // Unity's mousePosition still contains the pre-warp coordinates this frame.
                screenPos = new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f);
                centerCursorOnShow = false;
            }
            useSavedScreenPositionOnce = false;
            Ray headRay = camera.ScreenPointToRay(screenPos);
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

    private static bool CenterWindowCursor()
    {
        IntPtr window = GetActiveWindow();
        if (window == IntPtr.Zero || !GetClientRect(window, out NativeRect rect) || rect.Right <= 0 || rect.Bottom <= 0)
        {
            return false;
        }
        NativePoint center = new NativePoint { X = rect.Right / 2, Y = rect.Bottom / 2 };
        return ClientToScreen(window, ref center) && SetCursorPos(center.X, center.Y);
    }

    private static bool HasPointerHandler(GameObject target)
    {
        return target != null && (ExecuteEvents.GetEventHandler<IPointerClickHandler>(target) != null || ExecuteEvents.GetEventHandler<IPointerDownHandler>(target) != null || ExecuteEvents.GetEventHandler<IPointerEnterHandler>(target) != null);
    }

    private static bool IsTriggerOnly(GameObject target)
    {
        if (target == null)
        {
            return true;
        }
        Collider[] colliders = target.GetComponents<Collider>();
        if (colliders.Length == 0)
        {
            return false;
        }
        for (int index = 0; index < colliders.Length; index++)
        {
            if (colliders[index].enabled && !colliders[index].isTrigger)
            {
                return false;
            }
        }
        return true;
    }

    private bool TryFindNearbyCockpitSwitch(out RaycastResult assistResult)
    {
        assistResult = default;
        Camera camera = cameraAssembly != null ? cameraAssembly.MainCamera : null;
        if (camera == null || physicsRaycaster == null)
        {
            return false;
        }
        int hitCount = physicsRaycaster.gameObject.scene.GetPhysicsScene().SphereCast(
            mouseRay.origin,
            SwitchAssistRadius,
            mouseRay.direction,
            assistHits,
            SwitchAssistMaxDistance,
            physicsRaycaster.eventMask,
            QueryTriggerInteraction.UseGlobal);
        bool found = false;
        float bestRadialSqr = float.PositiveInfinity;
        float bestAlongRay = float.PositiveInfinity;
        RaycastHit bestHit = default;
        Vector3 bestPoint = default;
        for (int index = 0; index < hitCount; index++)
        {
            RaycastHit candidate = assistHits[index];
            Collider collider = candidate.collider;
            if (collider == null || !HasPointerHandler(collider.gameObject) || collider.GetComponentInParent<CockpitInteractable>() == null)
            {
                continue;
            }
            Vector3 point = candidate.distance > 0f ? candidate.point : collider.bounds.center;
            float alongRay = Vector3.Dot(point - mouseRay.origin, mouseRay.direction);
            if (alongRay <= 0f)
            {
                continue;
            }
            Vector3 rayPoint = mouseRay.GetPoint(alongRay);
            float radialSqr = (point - rayPoint).sqrMagnitude;
            if (!found || radialSqr < bestRadialSqr - 1e-6f || (Mathf.Abs(radialSqr - bestRadialSqr) <= 1e-6f && alongRay < bestAlongRay))
            {
                found = true;
                bestRadialSqr = radialSqr;
                bestAlongRay = alongRay;
                bestHit = candidate;
                bestPoint = point;
            }
        }
        if (!found)
        {
            return false;
        }
        Vector2 screenPosition = camera.WorldToScreenPoint(bestPoint);
        assistResult = new RaycastResult
        {
            gameObject = bestHit.collider.gameObject,
            module = physicsRaycaster,
            distance = Vector3.Distance(mouseRay.origin, bestPoint),
            index = 0f,
            depth = 0,
            sortingLayer = 0,
            sortingOrder = 0,
            worldPosition = bestPoint,
            worldNormal = bestHit.normal,
            screenPosition = screenPosition,
            displayIndex = (int)Display.RelativeMouseAt(screenPosition).z,
        };
        return true;
    }

    private void FilterPhysicsBackground(PointerEventData eventData, List<RaycastResult> results)
    {
        if (eventData.pointerId != mousePointerId || !(eventData is TrackedDeviceEventData trackedEventData))
        {
            return;
        }
        hasBackgroundHit = false;
        backgroundHitDistance = float.PositiveInfinity;
        // XR object selection targets interactables, not every decorative mesh
        // collider. Keep the same distinction when bridging pointer handlers.
        for (int index = results.Count - 1; index >= 0; index--)
        {
            RaycastResult hit = results[index];
            if (hit.module == physicsRaycaster && !HasPointerHandler(hit.gameObject))
            {
                if (hit.distance >= MinCursorDistance && hit.distance <= DefaultCursorDistance && hit.distance < backgroundHitDistance && !IsTriggerOnly(hit.gameObject))
                {
                    hasBackgroundHit = true;
                    backgroundHitDistance = hit.distance;
                }
                results.RemoveAt(index);
            }
        }
        if (results.Count == 0 && hasMouseRay && TryFindNearbyCockpitSwitch(out RaycastResult assistHit))
        {
            results.Add(assistHit);
            trackedEventData.rayHitIndex = 1;
        }
    }

    private void LateUpdate()
    {
        SyncSavedCursorPosition();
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
        Vector3 point;
        if (hit.isValid)
        {
            point = hit.worldPosition;
            fallbackCursorDistance = Mathf.Clamp(Vector3.Distance(mouseRay.origin, point), MinCursorDistance, DefaultCursorDistance);
        }
        else
        {
            float targetDistance = hasBackgroundHit ? backgroundHitDistance : fallbackCursorDistance;
            point = mouseRay.GetPoint(targetDistance);
        }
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
        bool hoveringCockpitSwitch = hit.isValid && hit.gameObject != null && hit.gameObject.GetComponentInParent<CockpitInteractable>() != null;
        Color baseColor = originalCursorImage.color;
        cursorImage.color = hoveringCockpitSwitch
            ? new Color(CockpitHoverColor.r, CockpitHoverColor.g, CockpitHoverColor.b, baseColor.a)
            : baseColor;
        cursorImage.rectTransform.pivot = originalCursorImage.rectTransform.pivot;
        float distance = Vector3.Distance(mouseRay.origin, point);
        float hoverScale = hoveringCockpitSwitch ? CockpitHoverScale : 1f;
        float width = 2f * distance * Mathf.Tan(cameraAssembly.MainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height) * CursorWidth * ConfigurationManager.Configuration.mouseCursorScale * hoverScale;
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
            if (cursorImage.defaultMaterial != null)
            {
                cursorMaterial = new Material(cursorImage.defaultMaterial);
                // World-space UI defaults to depth-testing against scene geometry,
                // which hides the cursor behind the nearby 3D cockpit mesh.
                // Stay within HDRP's k_RenderQueue_AllTransparent upper bound (3100).
                cursorMaterial.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
                cursorMaterial.renderQueue = CursorRenderQueue;
                cursorImage.material = cursorMaterial;
            }
        }
    }

    private void LeaveVr()
    {
        RestoreFileBrowser();
        if (bullseyeDot != null)
        {
            Destroy(bullseyeDot.gameObject);
        }
        if (dotMesh != null)
        {
            Destroy(dotMesh);
        }
        if (dotMaterial != null)
        {
            Destroy(dotMaterial);
        }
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
        if (cursorMaterial != null)
        {
            Destroy(cursorMaterial);
            cursorMaterial = null;
        }
        viewFrame = null;
        centerCursorOnShow = false;
        mousePointerId = -1;
        hasMouseRay = false;
        fallbackCursorDistance = DefaultCursorDistance;
        hasBackgroundHit = false;
        wasMouseVisible = false;
        hasSavedCursor = false;
        useSavedScreenPositionOnce = false;
    }

    private void OnDestroy()
    {
        LeaveVr();
        harmony?.UnpatchSelf();
        Instance = null;
    }

    private void ConfigureFileBrowserForVr(Canvas canvas, RectTransform rectTransform, RectTransform windowTR)
    {
        if (canvas == null || rectTransform == null || cameraAssembly == null)
        {
            return;
        }
        Camera camera = cameraAssembly.MainCamera;
        if (camera == null)
        {
            return;
        }

        if (!fileBrowserAdapted || fileBrowserCanvas != canvas)
        {
            fileBrowserCanvas = canvas;
            fileBrowserScaler = canvas.GetComponent<CanvasScaler>();
            fileBrowserGraphicRaycaster = canvas.GetComponent<GraphicRaycaster>();
            fileBrowserTrackedRaycaster = canvas.GetComponent<TrackedDeviceGraphicRaycaster>();
            addedFileBrowserTrackedRaycaster = fileBrowserTrackedRaycaster == null;
            fileBrowserOriginalRenderMode = canvas.renderMode;
            fileBrowserOriginalWorldCamera = canvas.worldCamera;
            fileBrowserOriginalSortingLayerId = canvas.sortingLayerID;
            fileBrowserOriginalSortingOrder = canvas.sortingOrder;
            fileBrowserOriginalScalerEnabled = fileBrowserScaler != null && fileBrowserScaler.enabled;
            fileBrowserOriginalRaycasterEnabled = fileBrowserGraphicRaycaster != null && fileBrowserGraphicRaycaster.enabled;
            fileBrowserOriginalSize = rectTransform.sizeDelta;
            fileBrowserOriginalScale = rectTransform.localScale;
            fileBrowserAdapted = true;
        }

        Vector2 canvasSize = fileBrowserScaler != null &&
            fileBrowserScaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize &&
            fileBrowserScaler.referenceResolution.x > 0f &&
            fileBrowserScaler.referenceResolution.y > 0f
            ? fileBrowserScaler.referenceResolution
            : new Vector2(1280f, 720f);

        if (fileBrowserScaler != null)
        {
            fileBrowserScaler.enabled = false;
        }
        if (fileBrowserGraphicRaycaster != null)
        {
            fileBrowserGraphicRaycaster.enabled = false;
        }
        if (fileBrowserTrackedRaycaster == null)
        {
            fileBrowserTrackedRaycaster = canvas.gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
        }
        fileBrowserTrackedRaycaster.enabled = true;

        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = camera;
        if (originalCursorCanvas != null)
        {
            canvas.sortingLayerID = originalCursorCanvas.sortingLayerID;
        }
        canvas.sortingOrder = Math.Min(fileBrowserOriginalSortingOrder, 32000);

        rectTransform.sizeDelta = canvasSize;
        PositionFileBrowserCanvas(rectTransform);
        if (windowTR != null)
        {
            windowTR.anchoredPosition = Vector2.zero;
        }
        GeneralManager.xwvmInputProvider?.SetCursorVisible(true);
    }

    private void PositionFileBrowserCanvas(RectTransform rectTransform)
    {
        Camera camera = cameraAssembly != null ? cameraAssembly.MainCamera : null;
        if (rectTransform == null || camera == null)
        {
            return;
        }

        const float distance = 1.8f;
        float frustumHeight = 2f * distance * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
        float frustumWidth = frustumHeight * ((float)Screen.width / Mathf.Max(1, Screen.height));
        float canvasAspect = rectTransform.sizeDelta.x / Mathf.Max(1f, rectTransform.sizeDelta.y);
        float worldHeight = Mathf.Min(0.9f, frustumHeight * 0.7f, (frustumWidth * 0.7f) / canvasAspect);

        float scale = worldHeight / Mathf.Max(1f, rectTransform.sizeDelta.y);
        rectTransform.localScale = new Vector3(scale, scale, scale);

        Vector3 origin = viewFrame != null ? viewFrame.TransformPoint(eyePosition) : camera.transform.position;
        Quaternion rotation = viewFrame != null ? viewFrame.rotation * eyeRotation : camera.transform.rotation;
        rectTransform.SetPositionAndRotation(origin + rotation * Vector3.forward * distance, rotation);
    }

    private void RestoreFileBrowser()
    {
        if (!fileBrowserAdapted)
        {
            return;
        }
        if (fileBrowserCanvas != null)
        {
            fileBrowserCanvas.renderMode = fileBrowserOriginalRenderMode;
            fileBrowserCanvas.worldCamera = fileBrowserOriginalWorldCamera;
            fileBrowserCanvas.sortingLayerID = fileBrowserOriginalSortingLayerId;
            fileBrowserCanvas.sortingOrder = fileBrowserOriginalSortingOrder;
            RectTransform rectTransform = (RectTransform)fileBrowserCanvas.transform;
            rectTransform.sizeDelta = fileBrowserOriginalSize;
            rectTransform.localScale = fileBrowserOriginalScale;
        }
        if (fileBrowserScaler != null)
        {
            fileBrowserScaler.enabled = fileBrowserOriginalScalerEnabled;
        }
        if (fileBrowserGraphicRaycaster != null)
        {
            fileBrowserGraphicRaycaster.enabled = fileBrowserOriginalRaycasterEnabled;
        }
        if (fileBrowserTrackedRaycaster != null)
        {
            if (addedFileBrowserTrackedRaycaster)
            {
                Destroy(fileBrowserTrackedRaycaster);
            }
            else
            {
                fileBrowserTrackedRaycaster.enabled = false;
            }
            fileBrowserTrackedRaycaster = null;
        }
        fileBrowserCanvas = null;
        fileBrowserScaler = null;
        fileBrowserGraphicRaycaster = null;
        addedFileBrowserTrackedRaycaster = false;
        fileBrowserAdapted = false;
    }

    [HarmonyPatch(typeof(SimpleFileBrowser.FileBrowser), "Show", typeof(string), typeof(string))]
    private static class FileBrowserVrPatch
    {
        private static void Postfix(Canvas ___canvas, RectTransform ___rectTransform, RectTransform ___windowTR)
        {
            if (Instance == null)
            {
                return;
            }
            if (Instance.InVr)
            {
                Instance.ConfigureFileBrowserForVr(___canvas, ___rectTransform, ___windowTR);
            }
            else
            {
                Instance.RestoreFileBrowser();
            }
        }
    }

    [HarmonyPatch(typeof(PlayerCameraAssembly), "ApplyXrStageToGameSpaceOffset")]
    private static class RecenterMousePatch
    {
        private static void Postfix(PlayerCameraAssembly __instance)
        {
            if (Instance == null || Instance.cameraAssembly != __instance || !Instance.InVr)
            {
                return;
            }

            // XWVM moves the XR origin without changing the camera anchor. Capture the
            // new eye pose on the next Update, after XWVM has repositioned the menu.
            Instance.viewFrame = null;
            Instance.hasMouseRay = false;
            Instance.hasSavedCursor = false;
            Instance.useSavedScreenPositionOnce = false;
            Instance.centerCursorOnShow = true;
        }
    }

    [HarmonyPatch(typeof(Xwvm.Cockpit.TargetingReticle), "SetDirectColor")]
    private static class BullseyeDotPatch
    {
        private static readonly int UnlitColor = Shader.PropertyToID("_UnlitColor");

        private static void Postfix(MeshRenderer ___mainBodyRenderer, Color ___offColor, Color ___onColor, Color color)
        {
            if (Instance == null || !Instance.InVr || ___mainBodyRenderer == null)
            {
                return;
            }

            // Only tint the idle reticle. XWVM controls the alpha and all firing and lock cues.
            ___offColor.a = color.a;
            bool show = color == ___offColor &&
                ConfigurationManager.Configuration.gameplayConfiguration.weaponConvergenceMode == GameplayConfiguration.WeaponConvergenceMode.Bullseye;
            if (!show)
            {
                if (Instance.bullseyeDot != null && Instance.bullseyeDot.transform.parent == ___mainBodyRenderer.transform)
                {
                    Instance.bullseyeDot.enabled = false;
                }
                return;
            }

            if (Instance.bullseyeDot == null || Instance.bullseyeDot.transform.parent != ___mainBodyRenderer.transform)
            {
                Instance.AttachBullseyeDot(___mainBodyRenderer);
            }
            if (Instance.bullseyeDot != null && Instance.bullseyeDot.transform.parent == ___mainBodyRenderer.transform)
            {
                ___onColor.a = color.a;
                Instance.dotMaterial.SetColor(UnlitColor, ___onColor);
                Instance.bullseyeDot.enabled = true;
            }
        }
    }

    private void AttachBullseyeDot(MeshRenderer body)
    {
        if (bullseyeDot != null)
        {
            bullseyeDot.enabled = false;
        }
        if (!body.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null ||
            filter.sharedMesh.name != "Crosshair_X_Wing_A_Wing_TIE" || filter.sharedMesh.vertexCount != 60)
        {
            return;
        }

        if (dotMesh == null)
        {
            // This mesh is CPU-unreadable in game. Match its centre vertices 56–59 in local space.
            const float r = 0.129000008f;
            dotMesh = new Mesh { name = "Bullseye centre" };
            dotMesh.vertices = new[] {
                new Vector3(r, r, 0), new Vector3(r, -r, 0),
                new Vector3(-r, -r, 0), new Vector3(-r, r, 0)
            };
            dotMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            dotMaterial = new Material(body.sharedMaterial);
        }
        if (bullseyeDot == null)
        {
            GameObject dot = new GameObject("Bullseye centre", typeof(MeshFilter), typeof(MeshRenderer));
            dot.GetComponent<MeshFilter>().sharedMesh = dotMesh;
            bullseyeDot = dot.GetComponent<MeshRenderer>();
            bullseyeDot.sharedMaterial = dotMaterial;
            bullseyeDot.shadowCastingMode = ShadowCastingMode.Off;
        }
        bullseyeDot.transform.SetParent(body.transform, false);
        bullseyeDot.gameObject.layer = body.gameObject.layer;
        bullseyeDot.sortingLayerID = body.sortingLayerID;
        bullseyeDot.sortingOrder = body.sortingOrder + 1;
    }

    [HarmonyPatch(typeof(Xwvm.Cockpit.HUDSelectionIndicator), "LateUpdate")]
    private static class TargetBoxOrientationPatch
    {
        private static void Postfix(
            Xwvm.Cockpit.HUDSelectionIndicator __instance,
            bool ____playerShipPresent,
            Camera ____playerCameraInstance,
            Vector3 ____hudTargetViewPosition)
        {
            if (Instance == null || !Instance.InVr || !____playerShipPresent || ____playerCameraInstance == null ||
                __instance.transform.localScale == Vector3.zero)
            {
                return;
            }

            Vector3 toTarget = ____hudTargetViewPosition - ____playerCameraInstance.transform.position;
            float sqrMag = toTarget.sqrMagnitude;
            if (sqrMag <= 1e-6f)
            {
                return;
            }

            Vector3 direction = toTarget / Mathf.Sqrt(sqrMag);
            Transform reference = ____playerCameraInstance.transform.parent;
            Vector3 up = reference != null ? reference.up : Vector3.up;
            if (Mathf.Abs(Vector3.Dot(direction, up)) > 0.999f)
            {
                up = reference != null ? reference.forward : Vector3.forward;
            }
            __instance.transform.rotation = Quaternion.LookRotation(direction, up);
        }
    }

    [HarmonyPatch(typeof(Xwvm.UI.PlayerShipController), "ApplyOverTheShoulderCockpitMode")]
    private static class OverTheShoulderHudPatch
    {
        private static void Postfix(Cockpit.CockpitInstruments ___instruments)
        {
            // Respect XWVM's "Exterior HUD" setting in VR over-the-shoulder mode too.
            if (Instance != null && Instance.InVr && ___instruments != null &&
                !ConfigurationManager.Configuration.gameplayConfiguration.showHudWithExteriorCamera)
            {
                ___instruments.SetActive(false);
            }
        }
    }

    [HarmonyPatch(typeof(Xwvm.UI.PlayerShipController), "SetGameplayConfig")]
    private static class OverTheShoulderHudConfigPatch
    {
        private static void Postfix(CameraCockpitMode ___cockpitMode, Cockpit.CockpitInstruments ___instruments, GameplayConfiguration config)
        {
            if (Instance != null && Instance.InVr && ___cockpitMode == CameraCockpitMode.OverTheShoulder &&
                ___instruments != null && config != null)
            {
                ___instruments.SetActive(config.showHudWithExteriorCamera);
            }
        }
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
