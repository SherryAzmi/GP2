package com.kneerehab.phone

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.util.AttributeSet
import android.view.View

/** Shows the picture after the face was hidden, with the measured leg drawn on it. */
class PictureView(context: Context, attributes: AttributeSet?) : View(context, attributes) {
    private var picture: Bitmap? = null
    private var pose: Pose? = null
    private var leg = Leg.Right
    private val place = RectF()
    private val smooth = Paint(Paint.FILTER_BITMAP_FLAG)
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        strokeWidth = 5 * resources.displayMetrics.density
        strokeCap = Paint.Cap.ROUND
    }

    fun show(hidden: Frame, pose: Pose?, leg: Leg) {
        picture = Bitmap.createBitmap(hidden.pixels, hidden.width, hidden.height, Bitmap.Config.ARGB_8888)
        this.pose = pose
        this.leg = leg
        invalidate()
    }

    fun clear() {
        picture = null
        pose = null
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        val picture = picture ?: return
        val scale = minOf(width / picture.width.toFloat(), height / picture.height.toFloat())
        val left = (width - picture.width * scale) / 2
        val top = (height - picture.height * scale) / 2
        place.set(left, top, left + picture.width * scale, top + picture.height * scale)
        canvas.drawBitmap(picture, null, place, smooth)

        val pose = pose ?: return
        val score = leg.score(pose)
        if (score < Pose.MIN_SCORE) return
        line.color = if (score >= 0.6f) Color.rgb(95, 208, 165) else Color.rgb(255, 194, 102)
        fun x(i: Int) = left + pose.x(i) * scale
        fun y(i: Int) = top + pose.y(i) * scale
        canvas.drawLine(x(leg.hip), y(leg.hip), x(leg.knee), y(leg.knee), line)
        canvas.drawLine(x(leg.knee), y(leg.knee), x(leg.ankle), y(leg.ankle), line)
        for (i in intArrayOf(leg.hip, leg.knee, leg.ankle)) canvas.drawCircle(x(i), y(i), line.strokeWidth * 1.6f, line)
    }
}
