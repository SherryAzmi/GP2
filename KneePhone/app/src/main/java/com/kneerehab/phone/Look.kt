package com.kneerehab.phone

import android.content.Context
import android.graphics.Canvas
import android.graphics.ColorFilter
import android.graphics.DashPathEffect
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.Rect
import android.graphics.Shader
import android.graphics.drawable.Drawable
import android.util.AttributeSet
import android.view.View

/** The website's half-circle knee gauge, from 0 to 140 degrees. */
class GaugeView(context: Context, attributes: AttributeSet?) : View(context, attributes) {
    private var angle: Double? = null
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeCap = Paint.Cap.ROUND
        strokeWidth = 13 * resources.displayMetrics.density
    }

    private var over = false

    fun show(angle: Double?, over: Boolean) {
        this.angle = angle
        this.over = over
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        val edge = line.strokeWidth / 2
        val size = minOf(width - 2 * edge, 2 * (height - 2 * edge))
        val left = (width - size) / 2
        fun arc(sweep: Float) = canvas.drawArc(left, edge, left + size, edge + size, 180f, sweep, false, line)
        line.color = context.getColor(R.color.surface_3)
        arc(180f)
        val angle = angle ?: return
        line.color = context.getColor(if (over) R.color.danger else R.color.sage_deep)
        arc((angle / 140 * 180).coerceIn(1.0, 180.0).toFloat())
    }
}

/** The website's background: a soft gradient with dashed movement lines. */
class Backdrop(private val context: Context) : Drawable() {
    private val density = context.resources.displayMetrics.density
    private val fill = Paint()
    private val dash = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 1.5f * density
        pathEffect = DashPathEffect(floatArrayOf(12 * density, 10 * density), 0f)
    }

    override fun onBoundsChange(bounds: Rect) {
        val colours = intArrayOf(R.color.back_from, R.color.back_mid, R.color.back_to).map(context::getColor).toIntArray()
        fill.shader = LinearGradient(bounds.width() * 0.3f, 0f, bounds.width() * 0.7f, bounds.height().toFloat(), colours, null,
            Shader.TileMode.CLAMP)
    }

    override fun draw(canvas: Canvas) {
        canvas.drawRect(bounds, fill)
        val w = bounds.width().toFloat()
        val h = bounds.height().toFloat()
        for ((colour, height) in listOf(0x66F47B5C to 0.12f, 0x661A9AA0 to 0.55f, 0x662FA67F to 0.78f)) {
            dash.color = colour
            canvas.drawPath(Path().apply {
                moveTo(0f, h * (height + 0.1f))
                cubicTo(w * 0.35f, h * (height + 0.16f), w * 0.6f, h * height, w, h * (height - 0.04f))
            }, dash)
        }
    }

    override fun setAlpha(alpha: Int) = Unit
    override fun setColorFilter(filter: ColorFilter?) = Unit

    @Deprecated("Android still asks for it")
    override fun getOpacity() = PixelFormat.OPAQUE
}

/** One line of a chart; a null value is a gap. */
class Line(val colour: Int, val points: List<Pair<Float, Float?>>, val dots: Boolean = false)

/** Angles over time, always from left to right. */
class ChartView(context: Context, private val lines: List<Line>, private val limit: Float? = null) : View(context) {
    private val density = resources.displayMetrics.density
    private val paint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val names = Paint(Paint.ANTI_ALIAS_FLAG).apply { textSize = 11 * resources.displayMetrics.scaledDensity; color = context.getColor(R.color.muted); typeface = resources.getFont(R.font.readex) }

    override fun onDraw(canvas: Canvas) {
        val all = lines.flatMap { it.points }
        val from = all.minOfOrNull { it.first } ?: return
        val span = (all.maxOf { it.first } - from).takeIf { it > 0 } ?: 1f
        val top = maxOf(90f, all.maxOf { it.second ?: 0f }, limit ?: 0f) + 5
        val left = names.measureText("180°") + 6 * density
        val edge = 8 * density
        fun x(v: Float) = left + edge + (v - from) / span * (width - left - 2 * edge)
        fun y(v: Float) = height - edge - v / top * (height - 2 * edge)
        paint.strokeWidth = density
        for (degrees in 0..top.toInt() step 30) {
            paint.color = context.getColor(R.color.line)
            canvas.drawLine(left, y(degrees.toFloat()), width.toFloat(), y(degrees.toFloat()), paint)
            canvas.drawText("$degrees°", 0f, y(degrees.toFloat()) + names.textSize / 3, names)
        }
        limit?.let {
            paint.color = context.getColor(R.color.danger)
            canvas.drawLine(left, y(it), width.toFloat(), y(it), paint)
        }
        for (line in lines) {
            paint.color = line.colour
            paint.strokeWidth = 2.5f * density
            for ((a, b) in line.points.zipWithNext()) if (a.second != null && b.second != null) canvas.drawLine(x(a.first), y(a.second!!), x(b.first), y(b.second!!), paint)
            if (line.dots) for ((time, value) in line.points) if (value != null) canvas.drawCircle(x(time), y(value), 4 * density, paint)
        }
    }
}
