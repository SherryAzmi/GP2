package com.kneerehab.phone

import ai.onnxruntime.OnnxTensor
import ai.onnxruntime.OrtEnvironment
import ai.onnxruntime.OrtSession
import java.nio.FloatBuffer
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min

/** One picture, pixels as 0xAARRGGBB. */
class Frame(val width: Int, val height: Int, val pixels: IntArray)

/**
 * Finds the patient and their 26 body points: YOLOX finds the person, RTMPose finds the points. Each frame's pose gives
 * the next frame's search box, so the slow person search runs only when nobody is being followed.
 * The sums copy rtmlib, which KneeTracker uses on the PC (PoseModelTest compares the two).
 */
class PoseModel(findModel: ByteArray, poseModel: ByteArray) : AutoCloseable {
    private val environment = OrtEnvironment.getEnvironment()
    private val find = session(findModel)
    private var pose = session(poseModel)
    private var box: FloatArray? = null

    /** How long the last pose took, without the person search. */
    var poseMillis = 0L
        private set

    private fun session(model: ByteArray): OrtSession {
        val options = OrtSession.SessionOptions()
        options.setIntraOpNumThreads(4)
        return environment.createSession(model, options)
    }

    fun changePoseModel(model: ByteArray) {
        val old = pose
        pose = session(model)
        old.close()
    }

    fun look(frame: Frame): Pose? {
        val where = box ?: findPerson(frame) ?: return null
        val start = System.nanoTime()
        val found = findPoints(frame, where)
        poseMillis = (System.nanoTime() - start) / 1_000_000
        if (found.scores.average() < Pose.MIN_SCORE) {
            box = null
            return null
        }
        box = boxAround(found)
        return found
    }

    /** The biggest person in the picture as left, top, right, bottom. */
    fun findPerson(frame: Frame): FloatArray? {
        val ratio = min(FIND_SIZE / frame.width.toFloat(), FIND_SIZE / frame.height.toFloat())
        val width = (frame.width * ratio).toInt()
        val height = (frame.height * ratio).toInt()
        val input = FloatArray(3 * FIND_SIZE * FIND_SIZE) { 114f }
        val stepX = frame.width / width.toFloat()
        val stepY = frame.height / height.toFloat()
        for (y in 0 until height) for (x in 0 until width) {
            val sx = ((x + 0.5f) * stepX - 0.5f).coerceIn(0f, frame.width - 1f)
            val sy = ((y + 0.5f) * stepY - 0.5f).coerceIn(0f, frame.height - 1f)
            sample(frame, sx, sy, input, y * FIND_SIZE + x, FIND_SIZE * FIND_SIZE, normalise = false)
        }
        var best: FloatArray? = null
        run(find, input, FIND_SIZE, FIND_SIZE) { output ->
            val boxes = output.get(0) as OnnxTensor
            val count = boxes.info.shape[1].toInt()
            val values = boxes.floatBuffer
            var bestArea = 0f
            for (i in 0 until count) {
                if (values.get(5 * i + 4) <= 0.3f) continue
                val found = FloatArray(4) { values.get(5 * i + it) / ratio }
                val area = (found[2] - found[0]) * (found[3] - found[1])
                if (area > bestArea) {
                    bestArea = area
                    best = found
                }
            }
        }
        return best
    }

    fun findPoints(frame: Frame, box: FloatArray): Pose {
        val centreX = (box[0] + box[2]) / 2
        val centreY = (box[1] + box[3]) / 2
        var width = (box[2] - box[0]) * 1.25f
        var height = (box[3] - box[1]) * 1.25f
        val shape = POSE_WIDTH / POSE_HEIGHT.toFloat()
        if (width > height * shape) height = width / shape else width = height * shape
        val step = width / POSE_WIDTH
        val input = FloatArray(3 * POSE_WIDTH * POSE_HEIGHT)
        for (y in 0 until POSE_HEIGHT) for (x in 0 until POSE_WIDTH) {
            sample(frame, centreX + (x - POSE_WIDTH / 2f) * step, centreY + (y - POSE_HEIGHT / 2f) * step,
                input, y * POSE_WIDTH + x, POSE_WIDTH * POSE_HEIGHT, normalise = true)
        }
        val points = FloatArray(2 * Pose.COUNT)
        val scores = FloatArray(Pose.COUNT)
        run(pose, input, POSE_WIDTH, POSE_HEIGHT) { output ->
            val across = (output.get(0) as OnnxTensor).floatBuffer
            val down = (output.get(1) as OnnxTensor).floatBuffer
            for (i in 0 until Pose.COUNT) {
                val bestX = strongest(across, i, 2 * POSE_WIDTH)
                val bestY = strongest(down, i, 2 * POSE_HEIGHT)
                scores[i] = (across.get(i * 2 * POSE_WIDTH + bestX) + down.get(i * 2 * POSE_HEIGHT + bestY)) / 2
                points[2 * i] = bestX / 2f * step + centreX - width / 2
                points[2 * i + 1] = bestY / 2f * step + centreY - height / 2
            }
        }
        return Pose(points, scores)
    }

    private fun strongest(values: FloatBuffer, row: Int, length: Int): Int {
        var best = 0
        for (i in 1 until length) if (values.get(row * length + i) > values.get(row * length + best)) best = i
        return best
    }

    private fun run(session: OrtSession, input: FloatArray, width: Int, height: Int, read: (OrtSession.Result) -> Unit) {
        val shape = longArrayOf(1, 3, height.toLong(), width.toLong())
        OnnxTensor.createTensor(environment, FloatBuffer.wrap(input), shape).use { tensor ->
            session.run(mapOf(session.inputNames.first() to tensor)).use(read)
        }
    }

    /** Blends the four pixels around x, y into the model's input, blue first; outside the picture is black. */
    private fun sample(frame: Frame, x: Float, y: Float, out: FloatArray, at: Int, plane: Int, normalise: Boolean) {
        val x0 = floor(x).toInt()
        val y0 = floor(y).toInt()
        val fx = x - x0
        val fy = y - y0
        var blue = 0f
        var green = 0f
        var red = 0f
        for (corner in 0..3) {
            val px = x0 + (corner and 1)
            val py = y0 + (corner shr 1)
            if (px < 0 || py < 0 || px >= frame.width || py >= frame.height) continue
            val weight = (if (corner and 1 == 0) 1 - fx else fx) * (if (corner shr 1 == 0) 1 - fy else fy)
            val pixel = frame.pixels[py * frame.width + px]
            blue += weight * (pixel and 255)
            green += weight * (pixel shr 8 and 255)
            red += weight * (pixel shr 16 and 255)
        }
        out[at] = if (normalise) (blue - 123.675f) / 58.395f else blue
        out[at + plane] = if (normalise) (green - 116.28f) / 57.12f else green
        out[at + 2 * plane] = if (normalise) (red - 103.53f) / 57.375f else red
    }

    override fun close() {
        find.close()
        pose.close()
    }

    companion object {
        private const val FIND_SIZE = 416
        private const val POSE_WIDTH = 192
        private const val POSE_HEIGHT = 256

        fun boxAround(pose: Pose): FloatArray {
            var left = Float.MAX_VALUE
            var top = Float.MAX_VALUE
            var right = -Float.MAX_VALUE
            var bottom = -Float.MAX_VALUE
            for (i in 0 until Pose.COUNT) {
                left = min(left, pose.x(i))
                right = max(right, pose.x(i))
                top = min(top, pose.y(i))
                bottom = max(bottom, pose.y(i))
            }
            val growX = (right - left) * 0.125f
            val growY = (bottom - top) * 0.125f
            return floatArrayOf(left - growX, top - growY, right + growX, bottom + growY)
        }
    }
}
