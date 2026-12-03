using UnityEngine;
using UnityEngine.UI;

// One line of the robot list (the RobotListHeader and RobotListRow prefabs): its text and its button. Rows also take clicks with a click count.
public class RobotListRow : MonoBehaviour
{
    [SerializeField] Text label;
    [SerializeField] Button button;
    [SerializeField] ClickRelay click;

    public Text Label { get { return label; } }
    public Button Button { get { return button; } }
    public ClickRelay Click { get { return click; } }
}
