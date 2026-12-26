using System.Collections;
using Meta.XR.MRUtilityKit;
using UnityEngine;

/// <summary>
/// AR check-up: the doctor wears the headset, sees the real room (passthrough) with the patient's live knee angle,
/// a graph and a bone overlay that bends with the knee. No game. After a short alignment (A on the right controller,
/// see LegFollower) the overlay follows the leg the webcam sees. Without it, a printed QR code with the text KNEE
/// places the overlay (where the headset supports QR tracking), or hold the right trigger to move it by hand.
/// End with Esc, the left menu button or STOP &amp; SAVE on the PC. The angle curve is saved to the patient.
/// Builds itself; the scene only needs the camera rig (with passthrough) and this component.
/// </summary>
public class CheckUpSession : MonoBehaviour
{
    public const string SceneName = "CheckUp";
    public const string MarkerText = "KNEE";
    Transform marker;
    const float Thigh = 0.42f, Shin = 0.45f;

    JointAngleCalculator angle;
    CameraPoseJoints sensor;
    TherapistMonitor monitor;
    Transform overlay, shin, rightHand;
    Transform thighBone, hipBall, shinBone, ankleBall;
    LegFollower follower;
    float started, limit = PatientRecord.DefaultSafetyLimit;
    AngleMeasure measure = new AngleMeasure();
    OriginTally tally;
    bool camera;
    readonly string sessionId = System.Guid.NewGuid().ToString();
    readonly string startedAt = System.DateTime.UtcNow.ToString("o");
    int alerts;
    bool above, saved;
    AudioSource audioSource;
    AudioClip alertClip;

    string treatedLeg; // as it was when the check-up started
    float Angle => angle ? angle.CurrentKneeAngle : 0f;

    IEnumerator Start()
    {
        BuildSensor();
        BuildOverlay();
        var p = SessionConfig.Patient;
        if (p != null)
        {
            limit = p.SafetyLimit;
            treatedLeg = p.operatedLeg;
            sensor.useLeftLeg = p.IsLeftLeg;
        }
        StartMarkerTracking();
        var rig = FindFirstObjectByType<OVRCameraRig>();
        if (rig) rightHand = rig.rightHandAnchor;
        // Not started yet: it needs the head pose to place its instructions.
        var followerObject = new GameObject("LegFollower");
        followerObject.SetActive(false);
        followerObject.transform.SetParent(transform, false);
        audioSource = gameObject.AddComponent<AudioSource>();
        alertClip = GeneratedAudio.Tone("SafetyAlert", new[] { 1000f, 0f, 1000f }, 0.1f, 0.4f);

        yield return new WaitForSeconds(1f); // let the headset pose arrive before placing things
        var head = Camera.main ? Camera.main.transform : transform;
        Vector3 forward = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
        if (forward == Vector3.zero) forward = Vector3.forward;
        overlay.SetPositionAndRotation(head.position + forward * 1.1f + Vector3.down * 0.7f,
                                       Quaternion.LookRotation(Vector3.Cross(Vector3.up, forward))); // seen from the side

        follower = followerObject.AddComponent<LegFollower>(); // Awake and Start run when switched on
        follower.Setup(sensor, rig);
        followerObject.SetActive(true);

        started = Time.time;
        monitor = TherapistMonitor.Create(transform, Read, true);
        monitor.SetVisible(true);
        SessionControls.Create(transform, End).SetVisible(true);
    }

    LiveReading Read() => new LiveReading
    {
        angle = Angle, target = -1f, limit = limit, alerts = alerts,
        cameraConnected = sensor.IsCamera, cameraLost = sensor.TrackingLost, leg = sensor.useLeftLeg ? "Left" : "Right",
        progress = $"AR check-up  ·  " + ResultText(),
    };

    static bool WantsBend => SessionConfig.CheckUpMeasures != WaveGameManager.Movement.Straighten;
    static bool WantsStraight => SessionConfig.CheckUpMeasures != WaveGameManager.Movement.Bend;

    string ResultText()
    {
        string bend = WantsBend ? "bend " + (measure.Has ? $"{measure.Bend:0}°" : "-") : "";
        string straight = WantsStraight ? "straightest " + (measure.Has ? $"{measure.Straight:0}°" : "-") : "";
        return bend + (WantsBend && WantsStraight ? "  ·  " : "") + straight;
    }

    void Update()
    {
        if (RehabInput.MenuPressed) { End(); return; }
        float a = Angle;
        PlaceOverlay(a);

        if (!monitor || SessionControls.Paused) return;
        if (sensor.IsCamera && !camera)
        {
            // What the simulator showed before the camera answered is not the patient: start again.
            camera = true;
            measure = new AngleMeasure();
            tally = default;
            alerts = 0;
            sensor.StartCounting();
        }
        if (!sensor.Fresh) { measure.Break(); return; }
        tally.Note(sensor.IsCamera);
        measure.Add(a, Time.deltaTime);
        if (SessionConfig.Patient is PatientRecord p && p.safetyLimit > 0f) limit = Mathf.Min(limit, p.SafetyLimit); // lowered on another device
        bool over = a > limit;
        if (over && !above)
        {
            alerts++;
            audioSource.PlayOneShot(alertClip);
        }
        above = over;
    }

    // Aligned: on the leg the camera sees, hidden when it can't. Otherwise placed by the marker or by hand.
    void PlaceOverlay(float kneeAngle)
    {
        if (follower && (follower.Aligned || follower.Aligning))
        {
            bool found = follower.TryGetLeg(out var hip, out var knee, out var ankle, out var normal);
            overlay.gameObject.SetActive(found);
            if (!found) return;
            Vector3 beyondKnee = knee - hip, down = ankle - knee; // the overlay's thigh lies behind its forward
            overlay.SetPositionAndRotation(knee, Quaternion.LookRotation(beyondKnee, Vector3.Cross(beyondKnee, normal)));
            shin.rotation = Quaternion.LookRotation(down, Vector3.Cross(down, normal));
            SetLengths(beyondKnee.magnitude, down.magnitude);
            return;
        }
        overlay.gameObject.SetActive(true);
        SetLengths(Thigh, Shin);
        shin.localRotation = Quaternion.AngleAxis(kneeAngle, Vector3.right); // 0 = straight, 90 = heel straight down
        if (marker && marker.gameObject.activeInHierarchy) // the marker's position, kept upright
            overlay.SetPositionAndRotation(marker.position, Quaternion.Euler(0f, marker.eulerAngles.y, 0f));
        else if (rightHand && follower && follower.TriggerHeld)
            overlay.SetPositionAndRotation(rightHand.position, Quaternion.Euler(0f, rightHand.eulerAngles.y, 0f));
    }

    void End()
    {
        Save();
        if (Application.CanStreamedLevelBeLoaded(SessionConfig.MenuScene)) SessionConfig.ReturnToMenu();
    }

    void OnApplicationQuit() => Save();

    void Save()
    {
        if (saved || !monitor || !SessionConfig.Active) return;
        saved = true;
        if (!measure.Has) return;
        PatientStore.RecordCheckUp(SessionConfig.PatientId, new SessionEntry
        {
            id = sessionId, started = startedAt, game = "CheckUp", origin = tally.Origin.ToString(),
            movement = SessionConfig.CheckUpMeasures.ToString(), leg = sensor.useLeftLeg ? "Left" : "Right", treatedLeg = treatedLeg,
            durationSeconds = Time.time - started, safetyAlerts = alerts,
            hasBend = WantsBend, bestAngle = WantsBend ? measure.Bend : 0f,
            hasExtension = WantsStraight, bestExtension = WantsStraight ? measure.Straight : 0f, settings = "AR check-up",
            hasCameraAngle = sensor.IsCamera && sensor.CameraAngle.HasValue, cameraAngle = sensor.CameraAngle ?? 0f, tracker = sensor.IsCamera ? sensor.Tracker : null,
            hasSeen = sensor.IsCamera && sensor.SeenPercent(sensor.useLeftLeg).HasValue, seenPercent = sensor.SeenPercent(sensor.useLeftLeg) ?? 0f,
        });
    }

    // Image anchor: follow a QR code whose text is KNEE. Silently does nothing where QR tracking is not supported.
    void StartMarkerTracking()
    {
        try
        {
            var mruk = MRUK.Instance;
            if (!mruk)
            {
                var go = new GameObject("MarkerTracking");
                go.SetActive(false);
                go.transform.SetParent(transform, false);
                mruk = go.AddComponent<MRUK>();
                mruk.SceneSettings = new MRUK.MRUKSettings { LoadSceneOnStartup = false };
                mruk.EnableWorldLock = false; // no room model is used: never move the camera rig
                go.SetActive(true);
            }
            var config = mruk.SceneSettings.TrackerConfiguration;
            config.QRCodeTrackingEnabled = true;
            mruk.SceneSettings.TrackerConfiguration = config;
            mruk.SceneSettings.TrackableAdded.AddListener(found =>
            {
                if (found.MarkerPayloadString == MarkerText) marker = found.transform;
            });
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[CheckUp] Marker tracking unavailable: " + e.Message);
        }
    }

    // The same sensor chain as the games: simulator (keyboard S / W) until the camera sends readings.
    void BuildSensor()
    {
        var go = new GameObject("KneeSensor");
        go.SetActive(false); // assign the joints before the components wake up
        go.transform.SetParent(transform, false);
        Transform Joint(string name, Vector3 at)
        {
            var joint = new GameObject(name).transform;
            joint.SetParent(go.transform, false);
            joint.localPosition = at;
            return joint;
        }
        var hip = Joint("Hip", new Vector3(0f, Thigh, 0f));
        var knee = Joint("Knee", Vector3.zero);
        var ankle = Joint("Ankle", new Vector3(0f, -Shin, 0f));
        var simulator = go.AddComponent<SimulatedLegJoints>();
        simulator.hipJoint = hip;
        simulator.kneeJoint = knee;
        simulator.ankleJoint = ankle;
        angle = go.AddComponent<JointAngleCalculator>();
        angle.hipJoint = hip;
        angle.kneeJoint = knee;
        angle.ankleJoint = ankle;
        sensor = go.AddComponent<CameraPoseJoints>();
        sensor.simulator = simulator;
        sensor.angleCalculator = angle;
        go.SetActive(true);
    }

    // A simple femur and tibia. Knee at the root, thigh pointing back, shin pivoting at the knee.
    void BuildOverlay()
    {
        overlay = new GameObject("BoneOverlay").transform;
        thighBone = Bone(overlay, 0.05f);
        hipBall = Ball(overlay, 0.09f);   // head of the femur
        Ball(overlay, 0.1f);              // knee joint
        shin = new GameObject("Shin").transform;
        shin.SetParent(overlay, false);
        shinBone = Bone(shin, 0.042f);
        ankleBall = Ball(shin, 0.07f);    // ankle
        SetLengths(Thigh, Shin);
    }

    void SetLengths(float thigh, float lower)
    {
        thighBone.localPosition = new Vector3(0f, 0f, -thigh / 2f);
        thighBone.localScale = new Vector3(0.05f, thigh / 2f, 0.05f);
        hipBall.localPosition = new Vector3(0f, 0f, -thigh);
        shinBone.localPosition = new Vector3(0f, 0f, lower / 2f);
        shinBone.localScale = new Vector3(0.042f, lower / 2f, 0.042f);
        ankleBall.localPosition = new Vector3(0f, 0f, lower);
    }

    static Transform Bone(Transform parent, float width)
    {
        var part = Part(PrimitiveType.Cylinder, parent, Vector3.zero);
        part.localRotation = Quaternion.Euler(90f, 0f, 0f);
        part.localScale = new Vector3(width, 0.2f, width);
        return part;
    }

    static Transform Ball(Transform parent, float size)
    {
        var part = Part(PrimitiveType.Sphere, parent, Vector3.zero);
        part.localScale = Vector3.one * size;
        return part;
    }

    static Transform Part(PrimitiveType type, Transform parent, Vector3 centre)
    {
        var go = GameObject.CreatePrimitive(type);
        Destroy(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = centre;
        // A material in Resources is always built into the game; the shape's own default one shows pink there.
        go.GetComponent<Renderer>().sharedMaterial = Resources.Load<Material>("BoneOverlay");
        return go.transform;
    }
}
