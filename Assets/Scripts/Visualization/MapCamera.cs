using UnityEngine;

// Mouse wheel zoom (towards the cursor), drag to pan, and a key to refit the whole board. For an orthographic camera
// looking at the board (0..worldSize on both axes, the board at the origin).
//
//   mouse wheel            zoom in / out towards the cursor
//   middle or right mouse  drag the map
//   W A S D / arrow keys   pan
//   F or Home              fit the whole board
//
// The zoom range runs from the whole board down to maxPixelsPerTile screen pixels per tile, so you can always see an
// individual tile but never zoom in so far that a tile fills the screen. Public methods are there so other code (and
// tests) can drive the camera.
[RequireComponent(typeof(Camera))]
public class MapCamera : MonoBehaviour
{
    [Tooltip("How much one notch of the mouse wheel zooms (0.12 = 12% of the view).")]
    [Range(0.02f, 0.5f)] public float zoomStep = 0.12f;
    [Tooltip("Closest zoom: this many screen pixels per tile.")]
    [Min(1f)] public float maxPixelsPerTile = 32f;
    [Tooltip("Keyboard pan speed, in view heights per second.")]
    public float keyboardPanSpeed = 0.8f;
    [Tooltip("How far the view may drift past the board edge, as a fraction of half the view (0 = never show anything outside the board).")]
    [Range(0f, 1f)] public float edgeOverscroll = 0.3f;
    [Tooltip("Tiles along the board side, used for the closest zoom. Read from the TileMap when there is one.")]
    public int fallbackTileResolution = 1028;

    Camera cam;
    Vector2 lastPointer;

    void Awake() { cam = GetComponent<Camera>(); }

    float BoardSize { get { return WorldSettings.Instance != null ? WorldSettings.Instance.worldSize : 10f; } }

    int TileResolution
    {
        get
        {
            TileMap tiles = FindTileMap();
            return tiles != null && tiles.Resolution > 0 ? tiles.Resolution : fallbackTileResolution;
        }
    }

    TileMap tileMap;
    TileMap FindTileMap()
    {
        if (tileMap == null) tileMap = Object.FindAnyObjectByType<TileMap>();
        return tileMap;
    }

    // orthographic size (half the view height, in world units) that shows the whole board
    public float MaxSize
    {
        get
        {
            float half = BoardSize * 0.5f;
            return Mathf.Max(half, half / Mathf.Max(cam.aspect, 0.01f)) * 1.05f;
        }
    }

    // orthographic size at which one tile is maxPixelsPerTile screen pixels tall
    public float MinSize
    {
        get
        {
            float tile = BoardSize / Mathf.Max(TileResolution, 1);
            return Mathf.Min(MaxSize, cam.pixelHeight * tile / (2f * maxPixelsPerTile));
        }
    }

    public float Size { get { return cam.orthographicSize; } }

    void Start()
    {
        GameInput.GetOrCreate().OnFitViewAction += GameInput_OnFitViewAction;
    }

    void OnDestroy()
    {
        if (GameInput.Instance != null) GameInput.Instance.OnFitViewAction -= GameInput_OnFitViewAction;
    }

    // F / Home: fit the whole board
    void GameInput_OnFitViewAction(object sender, System.EventArgs e)
    {
        Frame();
    }

    void Update()
    {
        if (cam == null) cam = GetComponent<Camera>();
        GameInput input = GameInput.Instance;
        if (input == null) return;

        // mouse wheel: zoom towards the pointer
        float zoom = input.GetZoomNotches();
        bool overUi = Mathf.Abs(zoom) > 0.001f && UiKit.IsOverUi(input.GetPointerPosition());        // the wheel belongs to a slider or a list there
        if (Mathf.Abs(zoom) > 0.001f && !overUi && input.IsPointerInsideScreen()) ZoomAt(input.GetPointerPosition(), zoom);

        // middle / right mouse: drag the map (the point grabbed stays under the pointer)
        Vector2 pointer = input.GetPointerPosition();
        if (input.WasPanPressedThisFrame()) lastPointer = pointer;
        if (input.IsPanHeld())
        {
            Vector2 delta = lastPointer - pointer;                                    // dragging the map moves the camera the other way
            Pan(delta * (2f * cam.orthographicSize / cam.pixelHeight));
            lastPointer = pointer;
        }

        // WASD / arrow keys
        Vector2 move = input.GetMoveVector();
        if (move != Vector2.zero) Pan(move * (keyboardPanSpeed * 2f * cam.orthographicSize * Time.unscaledDeltaTime));
    }
    // Fits the whole board.
    public void Frame()
    {
        float half = BoardSize * 0.5f;
        cam.orthographicSize = MaxSize;
        cam.transform.position = new Vector3(half, half, cam.transform.position.z);
    }

    // Centers the view on a world point; when the view shows more than `halfHeightTiles` tiles from the middle to the top it zooms in to that.
    public void FocusOn(Vector3 world, float halfHeightTiles)
    {
        if (cam == null) cam = GetComponent<Camera>();
        float tile = BoardSize / Mathf.Max(TileResolution, 1);
        cam.orthographicSize = Mathf.Clamp(Mathf.Min(cam.orthographicSize, halfHeightTiles * tile), MinSize, MaxSize);
        cam.transform.position = new Vector3(world.x, world.y, cam.transform.position.z);
        ClampToBoard();
    }

    // Zooms by 'notches' (positive = in) keeping the world point under screenPoint where it is on screen.
    public void ZoomAt(Vector2 screenPoint, float notches)
    {
        Vector3 before = cam.ScreenToWorldPoint(new Vector3(screenPoint.x, screenPoint.y, 0f));
        cam.orthographicSize = Mathf.Clamp(cam.orthographicSize * Mathf.Pow(1f - zoomStep, notches), MinSize, MaxSize);
        Vector3 after = cam.ScreenToWorldPoint(new Vector3(screenPoint.x, screenPoint.y, 0f));
        Vector3 p = cam.transform.position + (before - after);
        cam.transform.position = new Vector3(p.x, p.y, cam.transform.position.z);
        ClampToBoard();
    }

    // Moves the camera by a world-space offset, staying over the board.
    public void Pan(Vector2 worldDelta)
    {
        Vector3 p = cam.transform.position;
        cam.transform.position = new Vector3(p.x + worldDelta.x, p.y + worldDelta.y, p.z);
        ClampToBoard();
    }

    // keeps the view and the board overlapping sensibly along each axis: when the view is smaller than the board its
    // edges cannot leave the board, and when it is bigger the whole board stays inside it. Either way the camera has a
    // range to move in (so zooming towards the cursor works at every zoom level), and the range closes up to a single
    // point exactly when the view matches the board.
    public void ClampToBoard()
    {
        float size = BoardSize;
        float halfH = cam.orthographicSize, halfW = halfH * cam.aspect;
        Vector3 p = cam.transform.position;
        p.x = ClampAxis(p.x, halfW, size);
        p.y = ClampAxis(p.y, halfH, size);
        cam.transform.position = p;
    }

    float ClampAxis(float center, float viewHalf, float boardSize)
    {
        // the range closes to a single point where the view matches the board, which would make zooming towards a cursor
        // nudge the view around that zoom level, so the range is widened by a little overscroll (empty space past the edge)
        float a = viewHalf, b = boardSize - viewHalf, slack = edgeOverscroll * viewHalf;
        return Mathf.Clamp(center, Mathf.Min(a, b) - slack, Mathf.Max(a, b) + slack);
    }
}
