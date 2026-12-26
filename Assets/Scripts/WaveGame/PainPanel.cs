using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Asks the therapist for the patient's pain right after a session, on the PC's screen. Only then is the session
/// uploaded. If the program closes first, the session is already saved and the start menu asks.
/// </summary>
public class PainPanel : MonoBehaviour
{
    int answer = -2;

    public static IEnumerator Ask(string patientId, SessionEntry e)
    {
        if (!Moalejii.Configured) yield break;
        var root = new GameObject("PainPanel", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster), typeof(PainPanel));
        var panel = root.GetComponent<PainPanel>();
        DoctorPanel.ConfigureCanvas(root, false, 130);
        MainMenu.PainQuestion(root.transform, PatientStore.Get(patientId)?.name, value => panel.answer = value);
        while (panel.answer == -2) yield return null;
        e.hasPain = panel.answer >= 0;
        e.pain = Mathf.Max(0, panel.answer);
        PatientStore.Send(patientId, e.id);
        Destroy(root);
    }
}
