package com.kneerehab.phone

import kotlin.math.hypot
import kotlin.math.max

/**
 * Blurs the patient's face and nothing else. If the patient is lost for a moment, the last place of the face stays
 * blurred, wider, until they are found again or [HOLD_SECONDS] pass.
 */
class Privacy {
    class Circle(val x: Float, val y: Float, val radius: Float)

    private var last: Circle? = null
    private var lastSeen = 0.0

    fun hide(frame: Frame, pose: Pose?, seconds: Double): Frame {
        val face = if (pose != null) {
            head(pose).also { last = it; lastSeen = seconds }
        } else {
            last?.takeIf { seconds - lastSeen < HOLD_SECONDS }?.let { Circle(it.x, it.y, 1.5f * it.radius) }
        } ?: return frame
        val out = frame.pixels.copyOf()
        val soft = blurred(frame)
        for (y in max(0, (face.y - face.radius).toInt()) until minOf(frame.height, (face.y + face.radius).toInt() + 1)) {
            for (x in max(0, (face.x - face.radius).toInt()) until minOf(frame.width, (face.x + face.radius).toInt() + 1)) {
                val dx = x - face.x
                val dy = y - face.y
                if (dx * dx + dy * dy <= face.radius * face.radius) out[y * frame.width + x] = soft[y * frame.width + x]
            }
        }
        return Frame(frame.width, frame.height, out)
    }

    /** A circle that covers the head, generous on purpose, and wider when the head points are not sure. */
    fun head(pose: Pose): Circle {
        val sure = HEAD.filter { pose.scores[it] >= HEAD_SCORE }
        val known = sure.size >= 3
        val used = if (known) sure else HEAD.toList()
        val x = used.map { pose.x(it) }.average().toFloat()
        val y = used.map { pose.y(it) }.average().toFloat()
        val spread = used.maxOf { hypot(pose.x(it) - x, pose.y(it) - y) }
        val neck = hypot(pose.x(NECK) - x, pose.y(NECK) - y)
        val box = PoseModel.boxAround(pose)
        val body = max(box[2] - box[0], box[3] - box[1])
        val radius = maxOf(1.3f * spread, 1.15f * neck, 0.08f * body)
        return Circle(x, y, if (known) radius else minOf(1.4f * radius, 0.25f * body))
    }

    /** Averages big blocks (about 24 across the short side), then blends between them. No detail survives. */
    private fun blurred(frame: Frame): IntArray {
        val block = max(8, minOf(frame.width, frame.height) / 24)
        val columns = (frame.width + block - 1) / block
        val rows = (frame.height + block - 1) / block
        val sums = Array(3) { IntArray(columns * rows) }
        val counts = IntArray(columns * rows)
        for (y in 0 until frame.height) for (x in 0 until frame.width) {
            val cell = y / block * columns + x / block
            val pixel = frame.pixels[y * frame.width + x]
            sums[0][cell] += pixel shr 16 and 255
            sums[1][cell] += pixel shr 8 and 255
            sums[2][cell] += pixel and 255
            counts[cell]++
        }
        for (sum in sums) for (i in sum.indices) sum[i] /= counts[i]
        val out = IntArray(frame.pixels.size)
        for (y in 0 until frame.height) {
            val v = ((y + 0.5f) / block - 0.5f).coerceIn(0f, rows - 1f)
            val top = v.toInt()
            val bottom = minOf(top + 1, rows - 1)
            val fy = ((v - top) * 256).toInt()
            for (x in 0 until frame.width) {
                val u = ((x + 0.5f) / block - 0.5f).coerceIn(0f, columns - 1f)
                val left = u.toInt()
                val right = minOf(left + 1, columns - 1)
                val fx = ((u - left) * 256).toInt()
                var colour = 255
                for (sum in sums) {
                    val above = sum[top * columns + left] * (256 - fx) + sum[top * columns + right] * fx
                    val below = sum[bottom * columns + left] * (256 - fx) + sum[bottom * columns + right] * fx
                    colour = colour shl 8 or (above * (256 - fy) + below * fy shr 16)
                }
                out[y * frame.width + x] = colour
            }
        }
        return out
    }

    private companion object {
        val HEAD = intArrayOf(0, 1, 2, 3, 4, 17) // nose, eyes, ears, top of the head
        const val NECK = 18
        const val HEAD_SCORE = 0.4f
        const val HOLD_SECONDS = 2.0
    }
}
