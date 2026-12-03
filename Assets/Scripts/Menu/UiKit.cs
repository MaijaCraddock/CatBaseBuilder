using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

// Small UI helpers shared by the HUD scripts. The HUD itself (round buttons, robot list, ship screen) is built in the scene and in prefabs, not here.
public static class UiKit
{
    static readonly List<RaycastResult> uiHits = new List<RaycastResult>();

    // True when a UI element that takes clicks (a graphic with raycastTarget) is under the screen position, asked of the UI itself at this very moment:
    // EventSystem.IsPointerOverGameObject answers from the last UI update, which can be a frame behind a click that arrives with the pointer move.
    public static bool IsOverUi(Vector2 screenPosition)
    {
        EventSystem es = EventSystem.current;
        if (es == null) return false;
        uiHits.Clear();
        es.RaycastAll(new PointerEventData(es) { position = screenPosition }, uiHits);
        return uiHits.Count > 0;
    }
}

// clicks on a row, with the click count (2 = double click)
public class ClickRelay : MonoBehaviour, IPointerClickHandler
{
    public System.Action<int> onClick;
    public void OnPointerClick(PointerEventData e) { if (e.button == PointerEventData.InputButton.Left && onClick != null) onClick(e.clickCount); }
}
