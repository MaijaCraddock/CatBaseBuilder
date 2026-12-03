using UnityEngine;
using UnityEngine.UI;

// A button that clicks like the top of a pen: when pressed it quickly shrinks and turns a translucent grey, then grows back to full size while the
// grey fades out. It cannot be clicked again until it is back to the neutral state (size 1, no tint). The owner can also switch it off for its own
// reasons (Available = false: shown grey and dull, like a disabled button). Put it on the root of a button (a Button with transition None: this
// component colours the graphics itself, the root's and all its children's, so a round button with a picture greys as a whole).
// The cooldown (recoverSeconds) can follow another PenClick: the explorer button waits 3x as long as the robot button.
[RequireComponent(typeof(Button))]
public class PenClick : MonoBehaviour
{
    [SerializeField, Range(0.3f, 1f)] float pressedScale = 0.78f;
    [SerializeField] float pressSeconds = 0.07f;
    [Tooltip("How long it takes to grow back and lose the grey: the button cannot be used meanwhile.")]
    [SerializeField] float recoverSeconds = 0.9f;
    [Tooltip("When set, the recovery time is THAT button's recovery time times the multiplier (and recoverSeconds is ignored).")]
    [SerializeField] PenClick cooldownFrom;
    [SerializeField] float cooldownMultiplier = 3f;
    [SerializeField] Color pressedTint = new Color(0.55f, 0.55f, 0.58f, 0.45f);
    [SerializeField] Color unavailableTint = new Color(0.45f, 0.45f, 0.5f, 0.6f);

    enum Phase { Neutral, Pressing, Recovering }

    Button button;
    Graphic[] graphics;
    Color[] baseColors;
    Phase phase;
    float t;

    // set by the owner: false while the button's action cannot be done (it then looks grey and cannot be clicked)
    public bool Available { get; set; } = true;
    public bool Busy { get { return phase != Phase.Neutral; } }
    public float RecoverSeconds { get { return cooldownFrom != null ? cooldownFrom.RecoverSeconds * cooldownMultiplier : recoverSeconds; } }

    void Awake()
    {
        button = GetComponent<Button>();
        button.onClick.AddListener(StartClick);
        graphics = GetComponentsInChildren<Graphic>(true);
        baseColors = new Color[graphics.Length];
        for (int i = 0; i < graphics.Length; i++) baseColors[i] = graphics[i].color;
    }

    void OnDisable() { phase = Phase.Neutral; t = 0f; transform.localScale = Vector3.one; }

    void StartClick()
    {
        if (phase != Phase.Neutral) return;
        phase = Phase.Pressing;
        t = 0f;
        button.interactable = false;               // at once: a second click in the same frame must not get through
    }

    void Update()
    {
        float dt = Time.unscaledDeltaTime;
        float scale = 1f;
        Color rest = Available ? Color.white : unavailableTint;
        Color tint = rest;
        switch (phase)
        {
            case Phase.Pressing:
                t += dt / Mathf.Max(pressSeconds, 0.001f);
                scale = Mathf.Lerp(1f, pressedScale, Mathf.Clamp01(t));
                tint = Color.Lerp(Color.white, pressedTint, Mathf.Clamp01(t));
                if (t >= 1f) { phase = Phase.Recovering; t = 0f; }
                break;
            case Phase.Recovering:
                t += dt / Mathf.Max(RecoverSeconds, 0.001f);
                float u = 1f - Mathf.Clamp01(t);
                scale = Mathf.Lerp(pressedScale, 1f, 1f - u * u);                 // fast at first, slowing into neutral
                tint = Color.Lerp(pressedTint, rest, Mathf.Clamp01(t));
                if (t >= 1f) { phase = Phase.Neutral; t = 0f; }
                break;
        }
        transform.localScale = new Vector3(scale, scale, 1f);
        for (int i = 0; i < graphics.Length; i++)
            if (graphics[i] != null) graphics[i].color = baseColors[i] * tint;
        button.interactable = phase == Phase.Neutral && Available;
    }
}
