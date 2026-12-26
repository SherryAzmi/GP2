package com.kneerehab.phone

import android.Manifest
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.Configuration
import android.graphics.Color
import android.media.AudioManager
import android.media.ToneGenerator
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.os.VibrationEffect
import android.os.Vibrator
import android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS
import android.util.Log
import android.util.Size
import android.view.View
import android.view.WindowManager
import android.widget.Button
import android.widget.GridLayout
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.OnBackPressedCallback
import androidx.activity.SystemBarStyle
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.core.content.ContextCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.work.WorkManager
import org.json.JSONObject
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import kotlin.math.roundToInt

class MainActivity : ComponentActivity() {
    lateinit var clinic: Clinic
        private set
    private lateinit var pages: Pages
    private lateinit var picture: PictureView
    private lateinit var message: TextView
    private lateinit var allowCamera: Button
    private lateinit var legButtons: Map<Leg, Button>
    private lateinit var movementButtons: Map<Movement, Button>
    private lateinit var angleButton: Button
    private lateinit var bend: TextView
    private lateinit var gauge: GaugeView
    private lateinit var most: TextView
    private lateinit var straightest: TextView
    private lateinit var time: TextView
    private lateinit var record: Button

    private val cameraThread: ExecutorService = Executors.newSingleThreadExecutor()
    private val worker: ExecutorService = Executors.newSingleThreadExecutor() // the internet and the slow PIN sums

    /** Where the doctor is: the patients, a file, one of its sessions, measuring, or a small page of the account. */
    private enum class Place { Patients, File, Session, Measure, Pin, Old }
    private var place = Place.Patients
    private var file: PatientFile? = null
    private var session: JSONObject? = null
    private var movement = Movement.Both
    private val dialogs = mutableListOf<AlertDialog>()
    private val main = Handler(Looper.getMainLooper())
    private var asking = false // a finished measurement waits for "save" or "discard"
    private var wasOpen = false
    private var lastAlarm = 0.0
    private var tone: ToneGenerator? = null
    private var analysis: ImageAnalysis? = null

    // Written by the screen, read by the camera thread.
    @Volatile private var leg = Leg.Right
    @Volatile private var cameraAngle = 90
    @Volatile private var recording: Recording? = null

    // Only the camera thread uses these.
    private var model: PoseModel? = null
    private val tracker = KneeTracker()
    private val privacy = Privacy()
    private var poseTimes = mutableListOf<Long>()
    private var speedKnown = false
    @Volatile private var tracking = "rtmpose-fine"

    private val askCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { if (place == Place.Measure) showCameraState() }

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(SystemBarStyle.auto(Color.TRANSPARENT, Color.TRANSPARENT),
            SystemBarStyle.auto(Color.TRANSPARENT, Color.TRANSPARENT))
        super.onCreate(savedInstanceState)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        setContentView(R.layout.main)
        // No patient's name in the list of open apps. Older phones can only do it by refusing screenshots too.
        if (Build.VERSION.SDK_INT >= 33) setRecentsScreenshotEnabled(false) else window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        deleteSharedPreferences("settings") // the first version's shared key
        clinic = Clinic.get(this)
        pages = Pages(this, findViewById(R.id.page))
        picture = findViewById(R.id.picture)
        message = findViewById(R.id.message)
        allowCamera = findViewById(R.id.allow_camera)
        legButtons = mapOf(Leg.Right to findViewById(R.id.right), Leg.Left to findViewById(R.id.left))
        movementButtons = mapOf(Movement.Bend to findViewById(R.id.bend_only), Movement.Straighten to findViewById(R.id.straighten_only), Movement.Both to findViewById(R.id.both))
        angleButton = findViewById(R.id.angle)
        bend = findViewById(R.id.bend)
        gauge = findViewById(R.id.gauge)
        most = findViewById(R.id.most)
        straightest = findViewById(R.id.straightest)
        time = findViewById(R.id.time)
        record = findViewById(R.id.record)
        findViewById<View>(R.id.root).background = Backdrop(this)
        arrange(resources.configuration)
        ViewCompat.setOnApplyWindowInsetsListener(findViewById(R.id.root)) { view, insets ->
            val bars = insets.getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or
                WindowInsetsCompat.Type.ime())
            view.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            WindowInsetsCompat.CONSUMED
        }

        for ((side, button) in legButtons) button.setOnClickListener {
            leg = side
            showChoices()
        }
        for ((kind, button) in movementButtons) button.setOnClickListener {
            movement = kind
            showChoices()
        }
        angleButton.setOnClickListener {
            cameraAngle = ANGLES[(ANGLES.indexOf(cameraAngle) + 1) % ANGLES.size]
            showChoices()
        }
        record.setOnClickListener { if (recording == null) startRecording() else stopRecording() }
        findViewById<View>(R.id.back).setOnClickListener { goBack() }
        findViewById<View>(R.id.account).setOnClickListener { showAccount() }
        findViewById<View>(R.id.sync).setOnClickListener { upload() }
        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() { if (clinic.state == Clinic.State.SignedIn && place != Place.Patients) goBack() else finish() }
        })
        allowCamera.setOnClickListener {
            if (shouldShowRequestPermissionRationale(Manifest.permission.CAMERA)) askCamera.launch(Manifest.permission.CAMERA)
            else startActivity(Intent(ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null)))
        }
        showChoices()

        WorkManager.getInstance(this).getWorkInfosForUniqueWorkLiveData(Cloud.WORK).observe(this) { showSync() }
        Cloud.sendWaiting(this)
        showPlace()
    }

    private val look = object : Runnable {
        override fun run() {
            val before = clinic.state
            if (recording == null) clinic.check() else clinic.touch() // never locks while measuring
            if (clinic.state != before) showPlace()
            main.postDelayed(this, 10_000)
        }
    }

    override fun onStart() {
        super.onStart()
        val before = clinic.state
        clinic.check()
        if (clinic.state != before) showPlace()
        main.postDelayed(look, 10_000)
        showSync()
        if (place == Place.Measure && clinic.state == Clinic.State.SignedIn) showCameraState()
    }

    override fun onStop() {
        main.removeCallbacks(look)
        if (recording != null) stopRecording() // the camera stops too, so the measurement ends here
        picture.clear()
        super.onStop()
    }

    override fun onUserInteraction() {
        super.onUserInteraction()
        clinic.touch()
    }

    override fun onDestroy() {
        cameraThread.execute { model?.close() }
        cameraThread.shutdown()
        worker.shutdown()
        tone?.release()
        super.onDestroy()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        analysis?.targetRotation = ContextCompat.getDisplayOrDefault(this).rotation
        arrange(newConfig)
        showChoices()
        if (place == Place.File || place == Place.Session || place == Place.Patients) showPlace()
    }

    // Pages

    /** Runs [task] away from the screen; [then] gets null when it worked, or what to tell the doctor. */
    fun work(task: () -> Unit, then: (String?) -> Unit) = worker.execute {
        val trouble = try { task(); null } catch (e: Trouble) { words(e) } catch (e: Exception) {
            Log.e(TAG, "work", e)
            getString(R.string.broken)
        }
        runOnUiThread { if (!isDestroyed) { then(trouble); showSync() } }
    }

    fun words(e: Trouble) = getString(e.text, *e.values.map { it.toString() }.toTypedArray())

    fun show(builder: AlertDialog.Builder): AlertDialog = builder.show().also { dialog ->
        dialog.findViewById<TextView>(android.R.id.message)?.apply {
            typeface = resources.getFont(R.font.readex) // Android uses its own font here
            textDirection = View.TEXT_DIRECTION_LOCALE // an English name stays on the Arabic side
        }
        dialogs.removeAll { !it.isShowing }
        dialogs += dialog
    }

    /** Shows the page that fits: without a signed-in doctor nothing of a patient stays, not even behind a dialog. */
    fun showPlace() {
        val state = clinic.state
        val open = state == Clinic.State.SignedIn
        if (!open) {
            dialogs.forEach { it.dismiss() }
            dialogs.clear()
            file = null
            session = null
            place = Place.Patients
        }
        if (open && !wasOpen) Cloud.sendWaiting(this) // signing in may have given a new key
        wasOpen = open
        if (open && !asking && recording == null) clinic.draft?.let(::askToSave) // the app closed or locked before the answer
        val measuring = open && place == Place.Measure
        findViewById<View>(R.id.body).visibility = if (measuring) View.VISIBLE else View.GONE
        findViewById<View>(R.id.scroll).visibility = if (measuring) View.GONE else View.VISIBLE
        findViewById<View>(R.id.back).visibility = if (open && place != Place.Patients) View.VISIBLE else View.GONE
        findViewById<View>(R.id.account).visibility = if (open) View.VISIBLE else View.GONE
        if (!measuring) stopCamera()
        val file = file
        val session = session
        when {
            state == Clinic.State.SignedOut -> pages.signIn()
            state == Clinic.State.NeedsCode -> pages.code()
            state == Clinic.State.Locked -> pages.lock()
            place == Place.Pin -> pages.newPin { place = Place.Patients; showPlace() }
            place == Place.Old -> pages.old(oldReadings(filesDir))
            place == Place.File && file != null -> pages.file(file, false)
            place == Place.Session && file != null && session != null -> openSession(file, session)
            measuring -> showCameraState()
            else -> { place = Place.Patients; pages.patients(); offerPin() }
        }
        showSync()
    }

    private var pinOffered = false
    private fun offerPin() {
        if (clinic.hasPin || pinOffered) return
        pinOffered = true
        place = Place.Pin
        showPlace()
    }

    private fun top() = findViewById<View>(R.id.scroll).scrollTo(0, 0)

    private fun goBack() {
        if (recording != null) return
        place = if (place == Place.Measure || place == Place.Session) Place.File else Place.Patients
        if (place == Place.File) openFile(file!!.patient.id) else { file = null; showPlace(); top() }
    }

    fun openFile(id: String) {
        val saved = try { clinic.saved(id) } catch (e: Trouble) { Toast.makeText(this, words(e), Toast.LENGTH_LONG).show(); return }
        place = Place.File
        file = saved
        showPlace()
        pages.file(saved, true)
        top()
        var opened: PatientFile? = null
        work({ opened = clinic.open(id) }) { trouble ->
            if (clinic.state != Clinic.State.SignedIn) { showPlace(); return@work }
            if (place != Place.File || file?.patient?.id != id) return@work
            if (trouble != null) { // no access any more
                place = Place.Patients
                file = null
                showPlace()
                Toast.makeText(this, trouble, Toast.LENGTH_LONG).show()
                return@work
            }
            file = opened
            showPlace()
        }
    }

    fun openSession(of: PatientFile, row: JSONObject) {
        val moved = place != Place.Session
        place = Place.Session
        session = row
        findViewById<View>(R.id.back).visibility = View.VISIBLE
        pages.session(of, row, null, null)
        if (moved) top()
        var whole: JSONObject? = null
        work({ whole = clinic.details(row) }) { trouble -> if (place == Place.Session && session === row) pages.session(of, row, whole, trouble) }
    }

    /** After a cancel or move. */
    fun changed(patient: String) {
        Toast.makeText(this, R.string.done, Toast.LENGTH_SHORT).show()
        Cloud.sendWaiting(this)
        openFile(patient)
    }

    fun measure(of: PatientFile) {
        file = of
        leg = of.leg!!
        place = Place.Measure
        showPlace()
        if (!cameraAllowed()) askCamera.launch(Manifest.permission.CAMERA)
    }

    /** What waits stays on the phone, but goes up only after this doctor signs in again. */
    private fun askLeave() {
        val waiting = clinic.counts().first
        if (waiting == 0) leave()
        else show(AlertDialog.Builder(this).setTitle(R.string.sign_out).setMessage(getString(R.string.leave_waiting, waiting.toString()))
            .setPositiveButton(R.string.sign_out) { _, _ -> leave() }.setNegativeButton(R.string.close, null))
    }

    fun leave() = work({ clinic.signOut() }) { showPlace() }

    private fun upload() {
        work({ clinic.retryRefused() }) { Cloud.sendWaiting(this) }
    }

    private fun showSync() {
        val (waiting, refused) = clinic.counts()
        val text = findViewById<TextView>(R.id.sync)
        text.visibility = if (clinic.doctorName.isEmpty()) View.GONE else View.VISIBLE
        text.text = listOfNotNull(
            if (waiting > 0) getString(R.string.n_waiting, waiting.toString()) else null,
            if (refused > 0) getString(R.string.n_refused, refused.toString()) else null,
            if (!clinic.connected) getString(if (clinic.tooManyDevices) R.string.sync_devices else R.string.sync_sign_in) else null,
        ).ifEmpty { listOf(getString(R.string.all_uploaded)) }.joinToString(" · ")
    }

    private fun showAccount() {
        val old = oldReadings(filesDir).size
        val choices = listOfNotNull(
            getString(R.string.refresh) to { work({ clinic.refresh() }) { trouble -> if (trouble != null) Toast.makeText(this, trouble, Toast.LENGTH_LONG).show(); if (place == Place.Patients) showPlace() } },
            getString(R.string.send_now) to ::upload,
            (getString(R.string.old_readings, old.toString()) to { place = Place.Old; showPlace() }).takeIf { old > 0 },
            getString(R.string.change_pin) to { place = Place.Pin; showPlace() },
            getString(R.string.lock) to { clinic.lock(); showPlace() },
            getString(R.string.sign_out) to ::askLeave,
        )
        show(AlertDialog.Builder(this).setTitle(clinic.doctorName).setItems(choices.map { it.first }.toTypedArray()) { _, i -> choices[i].second() }
            .setNegativeButton(R.string.close, null))
    }

    /** Upright: the picture above the controls. On its side: next to them, or no room would be left for the picture. */
    private fun arrange(configuration: Configuration) {
        val wide = configuration.orientation == Configuration.ORIENTATION_LANDSCAPE
        val fill = LinearLayout.LayoutParams.MATCH_PARENT
        findViewById<LinearLayout>(R.id.body).orientation = if (wide) LinearLayout.HORIZONTAL else LinearLayout.VERTICAL
        findViewById<View>(R.id.camera).layoutParams =
            if (wide) LinearLayout.LayoutParams(0, fill, 1f) else LinearLayout.LayoutParams(fill, 0, 1f)
        findViewById<View>(R.id.panel).layoutParams =
            if (wide) LinearLayout.LayoutParams((330 * resources.displayMetrics.density).roundToInt(), fill)
            else LinearLayout.LayoutParams(fill, LinearLayout.LayoutParams.WRAP_CONTENT)
    }

    // Camera

    private fun cameraAllowed() =
        ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

    private fun showCameraState() {
        val allowed = cameraAllowed()
        allowCamera.visibility = if (allowed) View.GONE else View.VISIBLE
        record.isEnabled = allowed
        showChoices()
        say(getString(if (allowed) R.string.starting else R.string.camera_needed))
        if (allowed && analysis == null && place == Place.Measure) startCamera()
    }

    private fun startCamera() {
        val size = ResolutionSelector.Builder().setResolutionStrategy(
            ResolutionStrategy(Size(640, 480), ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER)).build()
        val analysis = ImageAnalysis.Builder()
            .setResolutionSelector(size)
            .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST) // late is worse than skipped
            .setOutputImageFormat(ImageAnalysis.OUTPUT_IMAGE_FORMAT_RGBA_8888)
            .setOutputImageRotationEnabled(true)
            .setTargetRotation(ContextCompat.getDisplayOrDefault(this).rotation)
            .build()
        this.analysis = analysis
        analysis.setAnalyzer(cameraThread, ::look)
        val provider = ProcessCameraProvider.getInstance(this)
        provider.addListener({
            try {
                if (this.analysis === analysis) provider.get().bindToLifecycle(this, CameraSelector.DEFAULT_BACK_CAMERA, analysis)
            } catch (e: Exception) {
                Log.e(TAG, "camera", e)
                this.analysis = null
                say(getString(R.string.camera_failed))
            }
        }, ContextCompat.getMainExecutor(this))
    }

    /** Only the measuring page uses the camera. */
    private fun stopCamera() {
        val analysis = analysis ?: return
        this.analysis = null
        analysis.clearAnalyzer()
        ProcessCameraProvider.getInstance(this).let { it.addListener({ it.get().unbind(analysis) }, ContextCompat.getMainExecutor(this)) }
        picture.clear()
    }

    /** One camera picture, on the camera thread. The picture on screen is this same one, so the blur can't lag behind. */
    private fun look(image: ImageProxy) {
        try {
            val seconds = SystemClock.elapsedRealtime() / 1000.0
            val frame = image.use {
                val bitmap = it.toBitmap()
                val pixels = IntArray(bitmap.width * bitmap.height)
                bitmap.getPixels(pixels, 0, bitmap.width, 0, 0, bitmap.width, bitmap.height)
                Frame(bitmap.width, bitmap.height, pixels)
            }
            val model = model ?: PoseModel(asset("find.onnx"), asset("pose_fine.onnx")).also { model = it }
            tracker.cameraAngle = cameraAngle
            val result = tracker.update(seconds, model.look(frame))
            if (result != null) keepUp(model)
            val hidden = privacy.hide(frame, result?.pose, seconds)
            val leg = leg
            val angle = result?.bend?.get(leg)
            val recording = recording
            recording?.add(seconds, angle)
            runOnUiThread { showLook(hidden, result?.pose, leg, angle, recording, seconds) }
        } catch (e: Exception) {
            Log.e(TAG, "look", e)
            runOnUiThread {
                picture.clear()
                say(getString(R.string.measuring_failed))
            }
        }
    }

    /** The accurate model first; if this phone is too slow for it, the lighter one. Never in the middle of a recording. */
    private fun keepUp(model: PoseModel) {
        if (speedKnown || recording != null) return
        poseTimes += model.poseMillis
        if (poseTimes.size < 20) return
        val usual = poseTimes.sorted()[poseTimes.size / 2]
        Log.i(TAG, "pose takes $usual ms")
        if (usual > SLOW_MILLIS) {
            model.changePoseModel(asset("pose_fast.onnx"))
            tracking = "rtmpose-fast"
        }
        speedKnown = true
    }

    private fun asset(name: String) = assets.open(name).use { it.readBytes() }

    // Screen

    fun showLook(hidden: Frame, pose: Pose?, leg: Leg, angle: Double?, recording: Recording?, seconds: Double) {
        if (isDestroyed) return
        picture.show(hidden, pose, leg)
        say(when {
            pose == null -> getString(R.string.nobody)
            angle == null -> getString(R.string.leg_hidden)
            else -> ""
        })
        bend.text = degrees(angle)
        gauge.show(angle, recording?.over == true)
        if (recording != null && recording === this.recording) {
            most.text = degrees(recording.bestBend)
            straightest.text = degrees(recording.straightest)
            alarm(recording.over, seconds)
            time.text = clock(recording.seconds(seconds))
            if (recording.tooLong(seconds)) stopRecording()
        }
    }

    /** Words, sound and vibration while the knee is past the patient's safety limit. */
    private fun alarm(on: Boolean, seconds: Double) {
        findViewById<View>(R.id.alarm).visibility = if (on) View.VISIBLE else View.GONE
        if (!on || seconds - lastAlarm < 1.0) return
        lastAlarm = seconds
        try {
            val tone = tone ?: ToneGenerator(AudioManager.STREAM_ALARM, 90).also { tone = it }
            tone.startTone(ToneGenerator.TONE_CDMA_ALERT_CALL_GUARD, 600)
        } catch (e: RuntimeException) { Log.w(TAG, "sound", e) } // the words and the vibration are still there
        getSystemService(Vibrator::class.java)?.vibrate(VibrationEffect.createOneShot(500, VibrationEffect.DEFAULT_AMPLITUDE))
    }

    private fun say(text: String) {
        message.text = text
        message.visibility = if (text.isEmpty()) View.GONE else View.VISIBLE
    }

    private fun showChoices() {
        val free = recording == null
        for ((button, chosen) in legButtons.map { it.value to (it.key == leg) } + movementButtons.map { it.value to (it.key == movement) }) {
            if (chosen) button.setBackgroundResource(R.drawable.button_seg) else button.background = null
            button.setTextColor(getColor(if (chosen) R.color.text else R.color.muted))
            button.isSelected = chosen
        }
        for ((side, button) in legButtons) button.contentDescription = legName(side)
        angleButton.text = if (cameraAngle == 90) getString(R.string.camera_side) else getString(R.string.camera_angle, degrees(cameraAngle.toDouble()))
        for (view in legButtons.values + movementButtons.values + listOf(angleButton, findViewById(R.id.back), findViewById(R.id.account))) view.isEnabled = free
        record.setText(if (free) R.string.start else R.string.stop)
        record.setBackgroundResource(if (free) R.drawable.button_start else R.drawable.button_stop)
        record.setTextColor(getColor(if (free) R.color.on_fill else R.color.on_danger))
        // Setting up shows the choices, recording shows the numbers: the picture keeps the rest of the room.
        findViewById<View>(R.id.choices).visibility = if (free && cameraAllowed()) View.VISIBLE else View.GONE
        findViewById<View>(R.id.tiles).visibility = if (free) View.GONE else View.VISIBLE
        if (free) findViewById<View>(R.id.alarm).visibility = View.GONE
        val upright = resources.configuration.orientation == Configuration.ORIENTATION_PORTRAIT
        findViewById<View>(R.id.hint).visibility = if (free && upright && cameraAllowed()) View.VISIBLE else View.GONE
        findViewById<TextView>(R.id.who).text = file?.patient?.name.orEmpty() + if (free) "" else "\n" + legName(leg)
    }

    private fun startRecording() {
        val file = file ?: return
        for (tile in listOf(most, straightest, time)) tile.text = degrees(null)
        // The limit belongs to the treated knee.
        recording = Recording(leg, movement, cameraAngle, file.limit.takeIf { leg == file.leg }, tracking, SystemClock.elapsedRealtime() / 1000.0)
        showChoices()
    }

    private fun stopRecording() {
        val reading = recording?.finish()
        recording = null
        showChoices()
        val file = file ?: return
        if (reading == null) {
            Toast.makeText(this, R.string.nothing_seen, Toast.LENGTH_LONG).show()
            return
        }
        val text = listOfNotNull(
            getString(R.string.result, file.patient.name, legName(reading.leg), degrees(reading.bestBend), degrees(reading.straightest), clock(reading.seconds), "\u2066${reading.seenPercent}%\u2069"),
            if (reading.overLimit) getString(R.string.over_limit_was) else null,
            if (reading.leg != file.leg) getString(R.string.result_other_leg) else if (reading.seenPercent < 70) getString(R.string.result_weak) else null,
            if ((reading.bestBend ?: 0.0) > 160 || (reading.straightest ?: 0.0) > 60) getString(R.string.result_too_big) else null,
        ).joinToString("\n\n")
        val draft = clinic.draftOf(reading, file, text)
        askToSave(draft)
        work({ clinic.hold(draft) }) { }
    }

    /** Asks until the reading is saved or discarded: a full disk or a closed app never loses it. */
    private fun askToSave(draft: JSONObject) {
        asking = true
        pain = null
        var answered = false
        show(AlertDialog.Builder(this).setTitle(R.string.result_title).setView(question(draft.getString("text"))).setCancelable(false)
            .setOnDismissListener { if (!answered) asking = false }
            .setPositiveButton(R.string.save) { _, _ ->
                answered = true
                work({ clinic.save(draft, pain) }) { trouble ->
                    asking = false
                    if (trouble == null) Cloud.sendWaiting(this) else if (clinic.state == Clinic.State.SignedIn) askToSave(draft)
                    Toast.makeText(this, trouble ?: getString(R.string.saved), Toast.LENGTH_LONG).show()
                }
            }
            .setNegativeButton(R.string.discard) { _, _ ->
                answered = true
                work({ clinic.dropDraft() }) { asking = false }
            })
    }
    private var pain: Int? = null

    /** The result and the pain question, 0 to 10 or not asked. */
    private fun question(text: String): View {
        val edge = (22 * resources.displayMetrics.density).roundToInt()
        val font = resources.getFont(R.font.readex)
        val box = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(edge, edge / 3, edge, 0) }
        fun line(words: String) = box.addView(TextView(this).apply { this.text = words; textSize = 15f; typeface = font; setTextColor(getColor(R.color.text)); setPadding(0, 0, 0, edge / 2); textAlignment = View.TEXT_ALIGNMENT_VIEW_START })
        line(text)
        line(getString(R.string.pain_question))
        val grid = GridLayout(this).apply { columnCount = 4 }
        val buttons = (listOf<Int?>(null) + (0..10)).associateWith { value ->
            Button(this, null, 0, R.style.Button).apply {
                this.text = value?.toString() ?: getString(R.string.not_asked)
                textSize = 13f
                setPadding(0, 0, 0, 0)
                minWidth = 0
                minimumWidth = 0
            }
        }
        fun paint() = buttons.forEach { (value, button) ->
            val chosen = value == pain
            button.isSelected = chosen
            button.setBackgroundResource(if (chosen) R.drawable.button_start else R.drawable.button_quiet)
            button.setTextColor(getColor(if (chosen) R.color.on_fill else R.color.text))
        }
        for ((value, button) in buttons) {
            button.setOnClickListener { pain = value; paint() }
            grid.addView(button, GridLayout.LayoutParams(GridLayout.spec(GridLayout.UNDEFINED), GridLayout.spec(GridLayout.UNDEFINED, 1f)).apply { width = 0; setMargins(4, 4, 4, 4) })
        }
        paint()
        box.addView(grid)
        return android.widget.ScrollView(this).apply { addView(box) }
    }

    fun legName(leg: Leg) = getString(if (leg == Leg.Right) R.string.right_leg else R.string.left_leg)

    fun degrees(value: Double?) = if (value == null) "–" else "\u2066${value.roundToInt()}°\u2069" // kept in order inside Arabic text

    fun clock(seconds: Double) = "%d:%02d".format(java.util.Locale.ROOT, seconds.toInt() / 60, seconds.toInt() % 60)

    private companion object {
        const val TAG = "KneePhone"
        const val SLOW_MILLIS = 80
        val ANGLES = listOf(90, 75, 60, 45)
    }
}
