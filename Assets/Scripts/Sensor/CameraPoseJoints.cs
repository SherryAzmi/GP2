using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// Receives the knee angles from the KneeTracker camera app (UDP on this PC, about 30 a second) and moves the
/// hip / knee / ankle joint points to match, so JointAngleCalculator and the games work as they did with the simulator.
/// Packet: {"left": 23.5, "right": 41.0} in degrees, 0 = straight; -1 means the camera can't see that leg.
/// A seen leg also has "left_leg" / "right_leg": hip, knee, ankle positions in the picture (see LegFollower).
/// Until the first reading arrives the simulator keeps running; after that it is switched off, and a lost leg
/// holds its last angle with <see cref="TrackingLost"/> set.
/// </summary>
public class CameraPoseJoints : MonoBehaviour
{
    public int port = 5065;
    [Tooltip("Follow the patient's left knee; the games set this from the operated leg")]
    public bool useLeftLeg;
    [Tooltip("Seconds without a reading before the leg counts as lost")]
    public float lostAfterSeconds = 0.5f;
    public SimulatedLegJoints simulator;
    [Tooltip("Gets its smoothing turned off once the camera is connected: KneeTracker already filters the angle")]
    public JointAngleCalculator angleCalculator;
    public Transform hipJoint;
    public Transform kneeJoint;
    public Transform ankleJoint;
    public float thighLength = 0.42f;
    public float shinLength = 0.45f;

    /// <summary>A reading has arrived at least once.</summary>
    public bool Connected { get; private set; }
    /// <summary>The camera was working but cannot see the leg right now.</summary>
    public bool TrackingLost => Connected && Time.time - lastGoodTime > lostAfterSeconds;
    /// <summary>The last angle received for the followed knee, degrees.</summary>
    public float LastAngle { get; private set; }
    /// <summary>Hip, knee and ankle of the followed leg in the camera picture, as fractions of it (y downwards).</summary>
    public Vector2[] LegImage { get; } = new Vector2[3];
    /// <summary>Goes up with every new leg position.</summary>
    public int LegSerial { get; private set; }
    /// <summary>The camera app sends where the leg is (older versions send angles only).</summary>
    public bool SendsLegPosition => LegSerial > 0;
    /// <summary>The leg's position in the picture is up to date.</summary>
    public bool LegSeen => SendsLegPosition && Time.unscaledTime - lastLegTime <= lostAfterSeconds;
    float lastLegTime;

    [Serializable]
    class Packet
    {
        public float left = -1f;
        public float right = -1f;
        public float[] left_leg;
        public float[] right_leg;
    }

    // What the second headset gets: the two angles only.
    [Serializable]
    class Angles
    {
        public float left = -1f;
        public float right = -1f;
    }

    UdpClient client;
    IPEndPoint relay; // a second headset on the same network that also receives the angles
    Thread thread;
    volatile bool running;
    readonly object latestLock = new object();
    string latest;
    float lastGoodTime;

    void Awake()
    {
        if (simulator)
        {
            if (!hipJoint) hipJoint = simulator.hipJoint;
            if (!kneeJoint) kneeJoint = simulator.kneeJoint;
            if (!ankleJoint) ankleJoint = simulator.ankleJoint;
        }
        if (!angleCalculator) angleCalculator = GetComponent<JointAngleCalculator>();
    }

    void OnEnable()
    {
        try
        {
            // On the PC only this computer may send. A standalone headset has to listen on the network.
            bool headset = Application.platform == RuntimePlatform.Android;
            client = new UdpClient(new IPEndPoint(headset ? IPAddress.Any : IPAddress.Loopback, port));
            ReadRelay();
        }
        catch (SocketException e)
        {
            Debug.LogWarning($"[CameraSensor] Could not listen on port {port}: {e.Message}");
            return;
        }
        running = true;
        thread = new Thread(Receive) { IsBackground = true };
        thread.Start();
    }

    // persistentDataPath/second-headset.txt holds the second headset's IP address; no file, nothing is sent out.
    void ReadRelay()
    {
        relay = null;
        string file = System.IO.Path.Combine(Application.persistentDataPath, "second-headset.txt");
        if (!System.IO.File.Exists(file)) return;
        if (IPAddress.TryParse(System.IO.File.ReadAllText(file).Trim(), out var address) && !IPAddress.IsLoopback(address)) relay = new IPEndPoint(address, port);
        else Debug.LogWarning($"[CameraSensor] {file} does not hold an IP address");
    }

    void OnDisable()
    {
        running = false;
        client?.Close(); // unblocks Receive
        client = null;
        thread = null;
    }

    void Receive()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (running)
        {
            try
            {
                byte[] data = client.Receive(ref from);
                string text = Encoding.UTF8.GetString(data);
                lock (latestLock) latest = text;
                // Only angles from this PC are passed on: the leg's position in the picture stays here.
                if (relay != null && IPAddress.IsLoopback(from.Address))
                {
                    try
                    {
                        byte[] angles = Encoding.UTF8.GetBytes(JsonUtility.ToJson(JsonUtility.FromJson<Angles>(text)));
                        using var sender = new UdpClient();
                        sender.Send(angles, angles.Length, relay);
                    }
                    catch (ArgumentException) { } // not a reading
                }
            }
            catch (SocketException) { if (!running) return; }
            catch (ObjectDisposedException) { return; }
        }
    }

    void Update()
    {
        string text;
        lock (latestLock)
        {
            text = latest;
            latest = null;
        }
        if (text == null) return;

        Packet packet;
        try
        {
            packet = JsonUtility.FromJson<Packet>(text);
        }
        catch (ArgumentException)
        {
            return;
        }
        if (packet == null) return;
        float angle = useLeftLeg ? packet.left : packet.right;
        if (angle < 0f) return; // that leg isn't seen: hold the last pose

        if (!Connected)
        {
            Connected = true;
            if (simulator) simulator.enabled = false;
            if (angleCalculator) angleCalculator.smoothing = 0f;
            Debug.Log("[CameraSensor] KneeTracker connected");
        }
        lastGoodTime = Time.time;
        LastAngle = angle;

        float[] leg = useLeftLeg ? packet.left_leg : packet.right_leg;
        if (leg != null && leg.Length == 6)
        {
            for (int i = 0; i < 3; i++) LegImage[i] = new Vector2(leg[i * 2], leg[i * 2 + 1]);
            lastLegTime = Time.unscaledTime;
            LegSerial++;
        }

        // Rebuild a leg with this knee angle: thigh up from the knee, shin swinging back as the knee bends.
        float rad = angle * Mathf.Deg2Rad;
        kneeJoint.localPosition = Vector3.zero;
        hipJoint.localPosition = new Vector3(0f, thighLength, 0f);
        ankleJoint.localPosition = new Vector3(0f, -Mathf.Cos(rad), Mathf.Sin(rad)) * shinLength;
    }
}
