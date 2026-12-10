using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

/// <summary>
/// Lines the webcam up with the headset, then says where the patient's leg is in the room.
/// Right controller: A starts (or restarts), the trigger marks a point, B cancels. For each of five points the doctor
/// touches the joint, pulls the trigger, moves out of the camera's way, and the camera reads where that joint is while
/// the patient holds still. Realign after moving the camera or recentring the headset.
/// </summary>
public class LegFollower : MonoBehaviour
{
    // What to touch, and which of the camera's joints that is: 0 hip, 1 knee, 2 ankle.
    static readonly (int joint, string ask)[] Steps =
    {
        (0, "Leg straight: touch the side of the HIP"),
        (1, "Leg straight: touch the side of the KNEE"),
        (2, "Leg straight: touch the outer ANKLE bone"),
        (2, "Bend the knee about halfway (45°), foot off the floor if needed: touch the ANKLE"),
        (2, "Bend the knee more (about 90°): touch the ANKLE"),
    };

    const float ClearSeconds = 4f, SampleSeconds = 1.5f;
    const int FewestSamples = 10;
    const float StillSpread = 0.015f;   // fraction of the picture
    const float WorstFit = 0.06f;       // metres
    const float WorstOffPlane = 0.10f;  // metres

    enum State { Idle, Touch, Clear, Sample }

    CameraPoseJoints sensor;
    OVRCameraRig rig;
    InputAction mark, start, cancel;
    GameObject panel;
    Text message;

    State state;
    int step, lastSerial;
    float until;
    Vector3 touched;
    string note = "";
    readonly List<Vector2> imagePoints = new List<Vector2>();
    readonly List<Vector3> roomPoints = new List<Vector3>(); // in the rig's tracking space
    readonly List<Vector2> samples = new List<Vector2>();

    LegMap map;
    readonly Vector2[] smoothed = new Vector2[3];
    bool smoothing;
    readonly List<XRInputSubsystem> subsystems = new List<XRInputSubsystem>();

    /// <summary>The camera is lined up with the headset.</summary>
    public bool Aligned => map != null;
    /// <summary>Alignment steps are running.</summary>
    public bool Aligning => state != State.Idle;
    /// <summary>The right trigger is held (read through the Input System: OVRInput gets no controller data here).</summary>
    public bool TriggerHeld => mark != null && mark.IsPressed();

    public void Setup(CameraPoseJoints source, OVRCameraRig cameraRig)
    {
        sensor = source;
        rig = cameraRig;
    }

    void Awake()
    {
        mark = Button("<XRController>{RightHand}/triggerPressed", "<Keyboard>/t");
        start = Button("<XRController>{RightHand}/primaryButton", "<Keyboard>/c");   // A
        cancel = Button("<XRController>{RightHand}/secondaryButton", "<Keyboard>/x"); // B
        BuildPanel();
    }

    static InputAction Button(string controller, string key)
    {
        var action = new InputAction(type: InputActionType.Button);
        action.AddBinding(controller);
        action.AddBinding(key);
        action.Enable();
        return action;
    }

    void Start()
    {
        DoctorPanel.PlaceInFront(panel, 1.3f);
        SubsystemManager.GetSubsystems(subsystems);
        foreach (var s in subsystems) s.trackingOriginUpdated += Recentred;
        if (OVRManager.display != null) OVRManager.display.RecenteredPose += OnRecentred;
    }

    void OnDestroy()
    {
        foreach (var s in subsystems) s.trackingOriginUpdated -= Recentred;
        if (OVRManager.display != null) OVRManager.display.RecenteredPose -= OnRecentred;
        mark?.Dispose();
        start?.Dispose();
        cancel?.Dispose();
    }

    void Recentred(XRInputSubsystem _) => OnRecentred();

    // Recentring moves the room's coordinates under the stored map, so the old alignment is wrong.
    void OnRecentred()
    {
        if (map == null && !Aligning) return;
        map = null;
        state = State.Idle;
        note = "The headset was recentred: align again.";
    }

    /// <summary>Hip, knee and ankle in the room; false when not aligned or the camera cannot see the leg.</summary>
    public bool TryGetLeg(out Vector3 hip, out Vector3 knee, out Vector3 ankle, out Vector3 normal)
    {
        hip = knee = ankle = normal = default;
        if (map == null || Aligning || !sensor || !sensor.LegSeen)
        {
            smoothing = false;
            return false;
        }
        float blend = smoothing ? 1f - Mathf.Exp(-Time.unscaledDeltaTime * 15f) : 1f;
        for (int i = 0; i < 3; i++) smoothed[i] = Vector2.Lerp(smoothed[i], sensor.LegImage[i], blend);
        smoothing = true;
        if (!map.TryMap(smoothed[0], out hip) || !map.TryMap(smoothed[1], out knee) || !map.TryMap(smoothed[2], out ankle))
            return false;
        // A leg has a believable size: anything else means the camera picked up something else.
        float thigh = Vector3.Distance(hip, knee), shin = Vector3.Distance(knee, ankle);
        if (thigh < 0.2f || thigh > 0.7f || shin < 0.2f || shin > 0.7f) return false;
        hip = ToWorld(hip);
        knee = ToWorld(knee);
        ankle = ToWorld(ankle);
        normal = rig ? rig.trackingSpace.TransformDirection(map.Normal) : map.Normal;
        return true;
    }

    Vector3 ToWorld(Vector3 tracking) => rig ? rig.trackingSpace.TransformPoint(tracking) : tracking;

    void Update()
    {
        if (start.WasPressedThisFrame()) Begin();
        else if (cancel.WasPressedThisFrame() && Aligning)
        {
            state = State.Idle;
            note = "Alignment cancelled.";
        }

        if (state == State.Touch && mark.WasPressedThisFrame()) Touch();
        else if (state == State.Clear && Time.unscaledTime >= until)
        {
            state = State.Sample;
            until = Time.unscaledTime + SampleSeconds;
            samples.Clear();
            lastSerial = sensor.LegSerial;
        }
        else if (state == State.Sample)
        {
            if (sensor.LegSeen && sensor.LegSerial != lastSerial)
            {
                lastSerial = sensor.LegSerial;
                samples.Add(sensor.LegImage[Steps[step].joint]);
            }
            if (Time.unscaledTime >= until) FinishPoint();
        }
        message.text = Describe();
    }

    void Begin()
    {
        map = null;
        imagePoints.Clear();
        roomPoints.Clear();
        step = 0;
        note = "";
        state = State.Touch;
        DoctorPanel.PlaceInFront(panel, 1.3f);
    }

    void Touch()
    {
        var device = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        bool tracked = device.isValid && device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked, out bool value) && value;
        if (!rig || !tracked)
        {
            note = "The right controller is not tracked. Hold it where the headset can see it, then try again.";
            return;
        }
        touched = rig.trackingSpace.InverseTransformPoint(rig.rightHandAnchor.position);
        note = "";
        state = State.Clear;
        until = Time.unscaledTime + ClearSeconds;
    }

    void FinishPoint()
    {
        state = State.Touch;
        if (samples.Count < FewestSamples)
        {
            note = "The camera could not see the leg. Move out of its way, then touch the same point again.";
            return;
        }
        Vector2 mean = Vector2.zero;
        foreach (var s in samples) mean += s / samples.Count;
        float spread = 0f;
        foreach (var s in samples) spread += (s - mean).sqrMagnitude / samples.Count;
        if (Mathf.Sqrt(spread) > StillSpread)
        {
            note = "The joint moved in the picture. Hold the leg still, then touch the same point again.";
            return;
        }
        // The two bent positions must really be somewhere new, or the map cannot be worked out.
        if (step >= 3 && (Vector2.Distance(mean, imagePoints[step - 1]) < 0.04f || Vector3.Distance(touched, roomPoints[step - 1]) < 0.08f))
        {
            note = "The ankle has hardly moved. Bend the knee more, then touch the ankle again.";
            return;
        }
        imagePoints.Add(mean);
        roomPoints.Add(touched);
        note = "Point saved.";
        if (++step < Steps.Length) return;

        state = State.Idle;
        var fitted = LegMap.TryCreate(imagePoints, roomPoints);
        if (fitted == null)
            note = "Alignment failed: the points do not make a usable shape. Press A to try again.";
        else if (fitted.PlaneError > WorstOffPlane)
            note = $"Alignment failed: the leg moved sideways ({fitted.PlaneError * 100f:0} cm). Keep it in one upright line, then press A.";
        else if (fitted.FitError > WorstFit)
            note = $"Alignment failed: the points disagree by {fitted.FitError * 100f:0} cm. Check the camera tracks the correct leg, then press A.";
        else
        {
            map = fitted;
            smoothing = false;
            note = "Aligned. Check that the bones sit on the leg.";
            Debug.Log($"[LegFollower] Aligned: fit {fitted.FitError * 100f:0.0} cm, off plane {fitted.PlaneError * 100f:0.0} cm");
        }
    }

    string Describe()
    {
        if (!sensor.Connected) return "Waiting for the camera app to see the leg.\nKeep the camera at the patient's side.";
        if (!sensor.SendsLegPosition) return "This camera app is an old version: it does not send the leg's position.";
        string extra = note.Length > 0 ? "\n\n" + note : "";
        switch (state)
        {
            case State.Touch:
                return $"POINT {step + 1} of {Steps.Length}\n{Steps[step].ask} with the controller, then pull the trigger.\nB = cancel{extra}";
            case State.Clear:
                return $"Now move away so the camera sees the whole leg.\nPatient: hold still.\n{Mathf.CeilToInt(until - Time.unscaledTime)}";
            case State.Sample:
                return "Reading the camera...\nPatient: hold still.";
            default:
                if (Aligned) return (sensor.LegSeen ? "Following the leg." : "The camera cannot see the leg.") + "\nA = align again" + extra;
                return "Press A on the right controller to put the bones on the leg.\nThe camera must stay still afterwards." + extra;
        }
    }

    // To the right of the centre; the physiotherapist's readings sit to the left.
    void BuildPanel()
    {
        panel = new GameObject("Root", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        panel.transform.SetParent(transform, false);
        DoctorPanel.ConfigureCanvas(panel, true, 91);
        var card = DoctorPanel.Child("Card", (RectTransform)panel.transform, new Color(0.02f, 0.13f, 0.24f, 0.95f));
        card.anchoredPosition = new Vector2(480f, 120f);
        card.sizeDelta = new Vector2(440f, 340f);
        message = DoctorPanel.Label(card, "", Vector2.zero, new Vector2(400f, 310f), 22, TextAnchor.MiddleCenter, Color.white);
        message.horizontalOverflow = HorizontalWrapMode.Wrap;
    }
}
