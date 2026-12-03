using System;
using UnityEngine;

// All player input goes through here (the same pattern as the CodeMonkey Kitchen Chaos GameInput): the generated
// PlayerInputActions wrapper is created and enabled once, one-shot actions are raised as C# events, and continuous values
// (move vector, zoom, pointer) are read by polling. Nothing else in the project reads UnityEngine.Input or the Input System
// directly, so a binding change or a device change only touches PlayerInputActions.inputactions and this class.
public class GameInput : MonoBehaviour
{
    public static GameInput Instance { get; private set; }

    public event EventHandler OnFitViewAction;
    public event EventHandler OnRegenerateAction;
    public event EventHandler OnCycleViewAction;
    public event EventHandler OnCycleTileLayerAction;
    public event EventHandler OnToggleSettingsAction;             // Esc: the settings screen
    public event EventHandler OnToggleFogAction;                  // G: fog of war on / off (debug)
    public event EventHandler OnSelectAction;                     // left mouse button: pick what is under the pointer

    [Tooltip("Raw mouse wheel units that make up one notch. Windows reports 120 per notch. Values of 1.5 or less are taken to be notches already. Raise this if zooming is too fast, lower it if it is too slow.")]
    [Min(1f)] public float scrollUnitsPerNotch = 120f;

    private PlayerInputActions playerInputActions;

    // Creates the GameInput object if the scene does not have one, so code that needs input never finds it missing.
    public static GameInput GetOrCreate()
    {
        if (Instance == null) new GameObject("GameInput").AddComponent<GameInput>();   // Awake runs inside AddComponent and sets Instance
        return Instance;
    }

    private void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }      // one GameInput only
        Instance = this;

        playerInputActions = new PlayerInputActions();
        playerInputActions.Player.Enable();

        playerInputActions.Player.FitView.performed += FitView_performed;
        playerInputActions.Player.Regenerate.performed += Regenerate_performed;
        playerInputActions.Player.CycleView.performed += CycleView_performed;
        playerInputActions.Player.CycleTileLayer.performed += CycleTileLayer_performed;
        playerInputActions.Player.Select.performed += Select_performed;
        playerInputActions.Player.ToggleFog.performed += ToggleFog_performed;
        playerInputActions.Player.ToggleSettings.performed += ToggleSettings_performed;
    }

    private void OnDestroy()
    {
        if (playerInputActions != null)
        {
            playerInputActions.Player.FitView.performed -= FitView_performed;
            playerInputActions.Player.Regenerate.performed -= Regenerate_performed;
            playerInputActions.Player.CycleView.performed -= CycleView_performed;
            playerInputActions.Player.CycleTileLayer.performed -= CycleTileLayer_performed;
            playerInputActions.Player.Select.performed -= Select_performed;
            playerInputActions.Player.ToggleFog.performed -= ToggleFog_performed;
            playerInputActions.Player.ToggleSettings.performed -= ToggleSettings_performed;
            playerInputActions.Player.Disable();     // disable before disposing, or Unity warns "Player.Disable() has not been called" (leak)
            playerInputActions.Dispose();
        }
        if (Instance == this) Instance = null;
    }

    private void FitView_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnFitViewAction?.Invoke(this, EventArgs.Empty); }
    private void Regenerate_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnRegenerateAction?.Invoke(this, EventArgs.Empty); }
    private void CycleView_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnCycleViewAction?.Invoke(this, EventArgs.Empty); }
    private void CycleTileLayer_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnCycleTileLayerAction?.Invoke(this, EventArgs.Empty); }
    private void ToggleSettings_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnToggleSettingsAction?.Invoke(this, EventArgs.Empty); }
    private void ToggleFog_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnToggleFogAction?.Invoke(this, EventArgs.Empty); }
    private void Select_performed(UnityEngine.InputSystem.InputAction.CallbackContext obj) { OnSelectAction?.Invoke(this, EventArgs.Empty); }

    // WASD / arrow keys: x = right, y = up. Not normalized, so an analog stick would keep its strength.
    public Vector2 GetMoveVector()
    {
        return playerInputActions.Player.Move.ReadValue<Vector2>();
    }

    // Mouse wheel this frame, in notches (positive = wheel forward).
    public float GetZoomNotches()
    {
        float raw = playerInputActions.Player.Zoom.ReadValue<float>();
        float notches = Mathf.Abs(raw) <= 1.5f ? raw : raw / scrollUnitsPerNotch;
        return Mathf.Clamp(notches, -3f, 3f);
    }

    // Pointer position in screen pixels (origin at the bottom left, like Camera.ScreenToWorldPoint expects).
    public Vector2 GetPointerPosition()
    {
        return playerInputActions.Player.PointerPosition.ReadValue<Vector2>();
    }

    public bool IsPointerInsideScreen()
    {
        Vector2 p = GetPointerPosition();
        return p.x >= 0f && p.y >= 0f && p.x <= Screen.width && p.y <= Screen.height;
    }

    // Middle or right mouse button, for dragging the map.
    public bool IsPanHeld() { return playerInputActions.Player.Pan.IsPressed(); }
    public bool WasPanPressedThisFrame() { return playerInputActions.Player.Pan.WasPressedThisFrame(); }
}
