package com.remotedesk.android.ui.session

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Path
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.text.Editable
import android.text.InputType
import android.text.TextWatcher
import android.view.Choreographer
import android.view.HapticFeedbackConstants
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.Surface
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.View
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputConnectionWrapper
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.FrameLayout
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.viewinterop.AndroidView
import com.remotedesk.android.policies.AndroidKeyMapper
import com.remotedesk.android.policies.AndroidStickyModifiers
import com.remotedesk.android.policies.MobileTouchGestureEngine
import com.remotedesk.android.policies.MobileViewportTransform
import com.remotedesk.android.policies.TouchEventAction
import com.remotedesk.android.policies.TouchFeedbackEvent
import com.remotedesk.android.policies.TouchInputMode
import com.remotedesk.android.policies.TouchInputSink
import com.remotedesk.android.policies.TouchPointer
import com.remotedesk.android.policies.ViewportTransformState
import com.remotedesk.android.streaming.StreamSessionManager
import com.remotedesk.android.streaming.StreamSessionManager.Companion.BTN_ACTION_PRESS
import com.remotedesk.android.streaming.StreamSessionManager.Companion.BTN_ACTION_RELEASE
import com.remotedesk.android.ui.viewmodel.AndroidTouchMode

private class TouchFeedbackOverlayView(context: Context) : View(context) {
    private val density = context.resources.displayMetrics.density

    private val cursorFillPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.WHITE
        style = Paint.Style.FILL
    }
    private val cursorStrokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        color = Color.BLACK
        style = Paint.Style.STROKE
        strokeWidth = 1.4f * density
        strokeJoin = Paint.Join.ROUND
    }
    private val cursorPath = Path().apply {
        moveTo(0f, 0f)
        lineTo(0f, 18f * density)
        lineTo(4.5f * density, 14f * density)
        lineTo(8.2f * density, 21f * density)
        lineTo(10.6f * density, 19.8f * density)
        lineTo(7.0f * density, 12.8f * density)
        lineTo(12.5f * density, 12.5f * density)
        close()
    }

    private val rippleStrokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 2.2f * density
    }
    private val rippleFillPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }
    private val holdRingStrokePaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.STROKE
        strokeWidth = 2.6f * density
    }
    private val holdRingFillPaint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
        style = Paint.Style.FILL
    }

    private var cursorX: Float = 0f
    private var cursorY: Float = 0f
    private var cursorDragging: Boolean = false
    var showCursor: Boolean = false
        set(value) {
            if (field != value) {
                field = value
                invalidate()
            }
        }

    private var rippleActive: Boolean = false
    private var rippleX: Float = 0f
    private var rippleY: Float = 0f
    private var rippleIsRightClick: Boolean = false
    private var rippleStartMs: Long = 0L

    private var armedActive: Boolean = false
    private var armedX: Float = 0f
    private var armedY: Float = 0f

    private var dragHaloActive: Boolean = false
    private var dragHaloX: Float = 0f
    private var dragHaloY: Float = 0f

    fun updateCursor(x: Float, y: Float, isDragging: Boolean) {
        cursorX = x
        cursorY = y
        cursorDragging = isDragging
        if (showCursor) {
            invalidate()
        }
    }

    fun handleFeedback(event: TouchFeedbackEvent) {
        when (event) {
            is TouchFeedbackEvent.TapRipple -> {
                armedActive = false
                dragHaloActive = false
                rippleActive = true
                rippleX = event.x
                rippleY = event.y
                rippleIsRightClick = event.isRightClick
                rippleStartMs = SystemClock.uptimeMillis()
                invalidate()
            }
            is TouchFeedbackEvent.LongPressArmed -> {
                armedActive = true
                armedX = event.x
                armedY = event.y
                dragHaloActive = false
                invalidate()
            }
            is TouchFeedbackEvent.DragActive -> {
                armedActive = false
                dragHaloActive = true
                dragHaloX = event.x
                dragHaloY = event.y
                invalidate()
            }
            TouchFeedbackEvent.DragEnded -> {
                armedActive = false
                dragHaloActive = false
                invalidate()
            }
            TouchFeedbackEvent.Clear -> {
                armedActive = false
                dragHaloActive = false
                rippleActive = false
                invalidate()
            }
        }
    }

    override fun onDraw(canvas: Canvas) {
        if (rippleActive) {
            val elapsed = SystemClock.uptimeMillis() - rippleStartMs
            if (elapsed in 0L..RIPPLE_DURATION_MS) {
                val progress = elapsed.toFloat() / RIPPLE_DURATION_MS.toFloat()
                val eased = 1f - (1f - progress) * (1f - progress)
                val radius = (8f + 22f * eased) * density
                val alpha = ((1f - progress) * 210f).toInt().coerceIn(0, 255)
                val baseColor = if (rippleIsRightClick) COLOR_RIGHT_CLICK else COLOR_LEFT_CLICK
                rippleStrokePaint.color = Color.argb(alpha, Color.red(baseColor), Color.green(baseColor), Color.blue(baseColor))
                rippleFillPaint.color = Color.argb((alpha * 0.22f).toInt(), Color.red(baseColor), Color.green(baseColor), Color.blue(baseColor))
                canvas.drawCircle(rippleX, rippleY, radius, rippleFillPaint)
                canvas.drawCircle(rippleX, rippleY, radius, rippleStrokePaint)
                postInvalidateOnAnimation()
            } else {
                rippleActive = false
            }
        }

        if (armedActive) {
            val radius = 24f * density
            holdRingFillPaint.color = Color.argb(46, 255, 159, 10)
            holdRingStrokePaint.color = Color.argb(230, 255, 159, 10)
            canvas.drawCircle(armedX, armedY, radius, holdRingFillPaint)
            canvas.drawCircle(armedX, armedY, radius, holdRingStrokePaint)
        }

        if (dragHaloActive) {
            val radius = 20f * density
            holdRingFillPaint.color = Color.argb(42, 10, 132, 255)
            holdRingStrokePaint.color = Color.argb(220, 10, 132, 255)
            canvas.drawCircle(dragHaloX, dragHaloY, radius, holdRingFillPaint)
            canvas.drawCircle(dragHaloX, dragHaloY, radius, holdRingStrokePaint)
        }

        if (showCursor) {
            if (cursorDragging) {
                holdRingFillPaint.color = Color.argb(46, 10, 132, 255)
                holdRingStrokePaint.color = Color.argb(210, 10, 132, 255)
                canvas.drawCircle(cursorX, cursorY, 13f * density, holdRingFillPaint)
                canvas.drawCircle(cursorX, cursorY, 13f * density, holdRingStrokePaint)
            }
            canvas.save()
            canvas.translate(cursorX, cursorY)
            canvas.drawPath(cursorPath, cursorFillPaint)
            canvas.drawPath(cursorPath, cursorStrokePaint)
            canvas.restore()
        }
    }

    companion object {
        private const val RIPPLE_DURATION_MS = 220L
        private val COLOR_LEFT_CLICK = Color.rgb(240, 246, 255)
        private val COLOR_RIGHT_CLICK = Color.rgb(255, 159, 10)
    }
}

private class RemoteImeEditText(context: Context) : EditText(context) {
    var onDeleteBackwardEmpty: (() -> Unit)? = null
    var onEnterPressed: (() -> Unit)? = null

    init {
        isSingleLine = true
        inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
        imeOptions = EditorInfo.IME_FLAG_NO_EXTRACT_UI or EditorInfo.IME_ACTION_NONE
        background = null
        setTextColor(Color.TRANSPARENT)
        isCursorVisible = false
        alpha = 0.01f
    }

    override fun onCreateInputConnection(outAttrs: EditorInfo): InputConnection? {
        val base = super.onCreateInputConnection(outAttrs) ?: return null
        return object : InputConnectionWrapper(base, true) {
            override fun deleteSurroundingText(beforeLength: Int, afterLength: Int): Boolean {
                val len = text?.length ?: 0
                if (len <= 1 && beforeLength > 0) {
                    onDeleteBackwardEmpty?.invoke()
                    return true
                }
                return super.deleteSurroundingText(beforeLength, afterLength)
            }

            override fun sendKeyEvent(event: KeyEvent): Boolean {
                if (event.action == KeyEvent.ACTION_DOWN) {
                    if (event.keyCode == KeyEvent.KEYCODE_DEL && (text?.length ?: 0) <= 1) {
                        onDeleteBackwardEmpty?.invoke()
                        return true
                    }
                    if (event.keyCode == KeyEvent.KEYCODE_ENTER || event.keyCode == KeyEvent.KEYCODE_NUMPAD_ENTER) {
                        onEnterPressed?.invoke()
                        return true
                    }
                }
                return super.sendKeyEvent(event)
            }
        }
    }
}

class RemoteStreamHostView(context: Context) : FrameLayout(context) {
    val surfaceView = SurfaceView(context)
    private val feedbackOverlay = TouchFeedbackOverlayView(context)
    private val imeEditText = RemoteImeEditText(context)
    private val mainHandler = Handler(Looper.getMainLooper())
    private val choreographer = Choreographer.getInstance()

    var session: StreamSessionManager? = null
        set(value) {
            if (field !== value) {
                cancelActiveInteraction()
                field = value
            }
        }

    var streamWidth: Int = 1920
        set(value) {
            if (field != value && value > 0) {
                field = value
                syncEngineMetrics()
                requestLayout()
            }
        }

    var streamHeight: Int = 1080
        set(value) {
            if (field != value && value > 0) {
                field = value
                syncEngineMetrics()
                requestLayout()
            }
        }

    var touchMode: AndroidTouchMode = AndroidTouchMode.DIRECT_TOUCH
        set(value) {
            if (field != value) {
                field = value
                feedbackOverlay.showCursor = (value == AndroidTouchMode.TRACKPAD)
                gestureEngine.setMode(value.toEngineMode())
            }
        }

    var trackpadSensitivity: Float = 1.25f
        set(value) {
            if (field != value) {
                field = value
                gestureEngine.setTrackpadSensitivity(value)
            }
        }

    var stickyModifiers: AndroidStickyModifiers = AndroidStickyModifiers()

    var onSurfaceReady: ((Surface, Int, Int) -> Unit)? = null
    var onSurfaceSizeChanged: ((Int, Int) -> Unit)? = null
    var onSurfaceDestroyed: (() -> Unit)? = null
    var onZoomChanged: ((Float) -> Unit)? = null
    var onImeActiveChanged: ((Boolean) -> Unit)? = null
    var onStickyModifiersConsumed: ((AndroidStickyModifiers) -> Unit)? = null

    private var surfaceAvailable = false
    private var isResettingImeText = false

    private var pendingLongPressRunnable: Runnable? = null
    private var isFlingCallbackScheduled = false
    private var lastFlingFrameNanos = 0L

    private val flingFrameCallback = object : Choreographer.FrameCallback {
        override fun doFrame(frameTimeNanos: Long) {
            if (!isFlingCallbackScheduled) return
            val dtSec = if (lastFlingFrameNanos > 0L) {
                ((frameTimeNanos - lastFlingFrameNanos).toDouble() / 1_000_000_000.0).toFloat()
            } else {
                1f / 60f
            }
            lastFlingFrameNanos = frameTimeNanos
            gestureEngine.onFlingFrame(dtSec)
            if (isFlingCallbackScheduled && gestureEngine.isFlinging) {
                choreographer.postFrameCallback(this)
            } else {
                isFlingCallbackScheduled = false
                lastFlingFrameNanos = 0L
            }
        }
    }

    private val gestureSink: TouchInputSink = object : TouchInputSink {
        override fun sendMousePosition(x: Short, y: Short, refWidth: Short, refHeight: Short) {
            val sess = session ?: return
            if (!sess.isStarted) return
            sess.sendMousePosition(x, y, refWidth, refHeight)
        }

        override fun sendMouseButton(pressed: Boolean, button: Int) {
            val sess = session ?: return
            if (!sess.isStarted) return
            val action = if (pressed) BTN_ACTION_PRESS else BTN_ACTION_RELEASE
            sess.sendMouseButton(action, button)
        }

        override fun sendScrollV(highResDelta: Short) {
            val sess = session ?: return
            if (!sess.isStarted) return
            sess.sendScrollV(highResDelta)
        }

        override fun sendScrollH(highResDelta: Short) {
            val sess = session ?: return
            if (!sess.isStarted) return
            sess.sendScrollH(highResDelta)
        }

        override fun onViewportChanged(transform: ViewportTransformState) {
            applySurfaceZoomPan(transform)
            onZoomChanged?.invoke(transform.zoomScale)
        }

        override fun onVirtualCursorChanged(
            streamX: Float,
            streamY: Float,
            viewX: Float,
            viewY: Float,
            isDragging: Boolean,
        ) {
            feedbackOverlay.updateCursor(viewX, viewY, isDragging)
        }

        override fun onHapticFeedback() {
            performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
        }

        override fun onVisualFeedback(event: TouchFeedbackEvent) {
            feedbackOverlay.handleFeedback(event)
        }

        override fun onFlingStateChanged(active: Boolean) {
            if (active) {
                startFlingLoop()
            } else {
                stopFlingLoop()
            }
        }

        override fun scheduleLongPress(delayMs: Long, token: Int) {
            clearLongPressRunnable()
            val runnable = Runnable {
                pendingLongPressRunnable = null
                gestureEngine.onLongPressTimeout(token)
            }
            pendingLongPressRunnable = runnable
            mainHandler.postDelayed(runnable, delayMs)
        }

        override fun cancelLongPress() {
            clearLongPressRunnable()
        }
    }

    private val gestureEngine: MobileTouchGestureEngine = MobileTouchGestureEngine(
        sink = gestureSink,
        initialMode = touchMode.toEngineMode(),
    )

    init {
        setBackgroundColor(Color.BLACK)
        isFocusable = true
        isFocusableInTouchMode = true
        feedbackOverlay.showCursor = (touchMode == AndroidTouchMode.TRACKPAD)

        addView(surfaceView, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        addView(feedbackOverlay, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        addView(imeEditText, LayoutParams(2, 2))

        imeEditText.translationX = -20f
        imeEditText.translationY = -20f

        configureSurfaceHolder()
        configureImeProxy()
    }

    private fun configureSurfaceHolder() {
        surfaceView.holder.addCallback(object : SurfaceHolder.Callback {
            override fun surfaceCreated(holder: SurfaceHolder) {
                surfaceAvailable = true
                val w = surfaceView.width.coerceAtLeast(1)
                val h = surfaceView.height.coerceAtLeast(1)
                onSurfaceReady?.invoke(holder.surface, w, h)
            }

            override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                surfaceAvailable = true
                onSurfaceSizeChanged?.invoke(width.coerceAtLeast(1), height.coerceAtLeast(1))
            }

            override fun surfaceDestroyed(holder: SurfaceHolder) {
                surfaceAvailable = false
                cancelActiveInteraction()
                onSurfaceDestroyed?.invoke()
            }
        })
    }

    private fun configureImeProxy() {
        imeEditText.setText(SENTINEL_PREFIX)
        imeEditText.setSelection(SENTINEL_PREFIX.length)

        imeEditText.addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(s: Editable?) {
                if (isResettingImeText) return
                val text = s?.toString().orEmpty()
                val composingStart = BaseInputConnection.getComposingSpanStart(s ?: return)
                if (composingStart != -1) return

                if (text.isEmpty()) {
                    resetImeSentinel()
                    sendBackspaceKey()
                    return
                }

                val committed = if (text.startsWith(SENTINEL_PREFIX)) {
                    text.substring(SENTINEL_PREFIX.length)
                } else {
                    text
                }
                resetImeSentinel()
                if (committed.isNotEmpty()) {
                    val sticky = stickyModifiers.copy()
                    AndroidKeyMapper.sendTextWithStickyModifiers(session, committed, sticky)
                    if (sticky != stickyModifiers) {
                        stickyModifiers = sticky
                        onStickyModifiersConsumed?.invoke(sticky)
                    }
                }
            }
        })

        imeEditText.setOnEditorActionListener { _, _, _ ->
            sendEnterKey()
            true
        }

        imeEditText.setOnKeyListener { _, keyCode, event ->
            if (event.action == KeyEvent.ACTION_DOWN) {
                if (keyCode == KeyEvent.KEYCODE_DEL && (imeEditText.text?.length ?: 0) <= 1) {
                    sendBackspaceKey()
                    return@setOnKeyListener true
                }
                if (keyCode == KeyEvent.KEYCODE_ENTER || keyCode == KeyEvent.KEYCODE_NUMPAD_ENTER) {
                    sendEnterKey()
                    return@setOnKeyListener true
                }
            }
            false
        }

        imeEditText.onDeleteBackwardEmpty = { sendBackspaceKey() }
        imeEditText.onEnterPressed = { sendEnterKey() }
    }

    private fun resetImeSentinel() {
        isResettingImeText = true
        imeEditText.setText(SENTINEL_PREFIX)
        imeEditText.setSelection(SENTINEL_PREFIX.length)
        isResettingImeText = false
    }

    fun setImeKeyboardVisible(visible: Boolean) {
        cancelActiveInteraction()
        val imm = context.getSystemService(Context.INPUT_METHOD_SERVICE) as? InputMethodManager ?: return
        if (visible) {
            resetImeSentinel()
            imeEditText.requestFocus()
            imm.showSoftInput(imeEditText, InputMethodManager.SHOW_IMPLICIT)
            onImeActiveChanged?.invoke(true)
        } else {
            imm.hideSoftInputFromWindow(imeEditText.windowToken, 0)
            requestFocus()
            onImeActiveChanged?.invoke(false)
        }
    }

    fun resetZoom() {
        gestureEngine.resetZoom()
    }

    fun cancelActiveInteraction() {
        clearLongPressRunnable()
        stopFlingLoop()
        gestureEngine.cancelActiveInteraction()
    }

    fun currentSurfaceSize(): Pair<Int, Int> =
        surfaceView.width.coerceAtLeast(1) to surfaceView.height.coerceAtLeast(1)

    fun handleHardwareKeyEvent(event: KeyEvent): Boolean {
        val sess = session ?: return false
        if (!sess.isStarted) return false
        val mapped = AndroidKeyMapper.mapKeyEvent(event) ?: return false
        val action = when (event.action) {
            KeyEvent.ACTION_DOWN -> StreamSessionManager.KEY_DOWN
            KeyEvent.ACTION_UP -> StreamSessionManager.KEY_UP
            else -> return false
        }
        val mods = AndroidKeyMapper.moonlightModifiers(event.metaState, mapped.isExtended)
        sess.sendKeyEvent(mapped.moonlightKeyCode, action, mods)
        return true
    }

    override fun onKeyDown(keyCode: Int, event: KeyEvent): Boolean =
        if (handleHardwareKeyEvent(event)) true else super.onKeyDown(keyCode, event)

    override fun onKeyUp(keyCode: Int, event: KeyEvent): Boolean =
        if (handleHardwareKeyEvent(event)) true else super.onKeyUp(keyCode, event)

    override fun onWindowFocusChanged(hasWindowFocus: Boolean) {
        super.onWindowFocusChanged(hasWindowFocus)
        if (!hasWindowFocus) {
            cancelActiveInteraction()
        }
    }

    override fun onVisibilityChanged(changedView: View, visibility: Int) {
        super.onVisibilityChanged(changedView, visibility)
        if (visibility != VISIBLE) {
            cancelActiveInteraction()
        }
    }

    override fun onDetachedFromWindow() {
        cancelActiveInteraction()
        super.onDetachedFromWindow()
    }

    override fun onLayout(changed: Boolean, left: Int, top: Int, right: Int, bottom: Int) {
        val hostW = (right - left).coerceAtLeast(1)
        val hostH = (bottom - top).coerceAtLeast(1)
        val rect = MobileViewportTransform.computeLetterboxRect(
            hostWidth = hostW,
            hostHeight = hostH,
            streamWidth = streamWidth.coerceAtLeast(1),
            streamHeight = streamHeight.coerceAtLeast(1),
        )
        surfaceView.layout(
            rect.offsetX,
            rect.offsetY,
            rect.offsetX + rect.drawWidth,
            rect.offsetY + rect.drawHeight,
        )
        feedbackOverlay.layout(0, 0, hostW, hostH)
        imeEditText.layout(-20, -20, -18, -18)

        syncEngineMetrics(hostW, hostH)
        applySurfaceZoomPan(gestureEngine.viewport)
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        val action = when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> TouchEventAction.DOWN
            MotionEvent.ACTION_POINTER_DOWN -> TouchEventAction.POINTER_DOWN
            MotionEvent.ACTION_MOVE -> TouchEventAction.MOVE
            MotionEvent.ACTION_POINTER_UP -> TouchEventAction.POINTER_UP
            MotionEvent.ACTION_UP -> TouchEventAction.UP
            MotionEvent.ACTION_CANCEL -> TouchEventAction.CANCEL
            else -> return true
        }

        val count = event.pointerCount
        val pointers = ArrayList<TouchPointer>(count)
        for (i in 0 until count) {
            pointers.add(
                TouchPointer(
                    id = event.getPointerId(i),
                    x = event.getX(i),
                    y = event.getY(i),
                ),
            )
        }
        val actionPointerId = if (event.actionIndex in 0 until count) {
            event.getPointerId(event.actionIndex)
        } else {
            -1
        }

        gestureEngine.onTouchEvent(
            action = action,
            pointers = pointers,
            timeMs = event.eventTime,
            actionPointerId = actionPointerId,
        )
        return true
    }

    private fun syncEngineMetrics(
        hostW: Int = width.coerceAtLeast(1),
        hostH: Int = height.coerceAtLeast(1),
    ) {
        gestureEngine.updateMetrics(
            hostWidth = hostW,
            hostHeight = hostH,
            streamWidth = streamWidth.coerceAtLeast(1),
            streamHeight = streamHeight.coerceAtLeast(1),
            density = resources.displayMetrics.density.coerceAtLeast(0.75f),
        )
    }

    private fun applySurfaceZoomPan(transform: ViewportTransformState) {
        surfaceView.pivotX = surfaceView.width * 0.5f
        surfaceView.pivotY = surfaceView.height * 0.5f
        surfaceView.scaleX = transform.zoomScale
        surfaceView.scaleY = transform.zoomScale
        surfaceView.translationX = transform.panOffsetX
        surfaceView.translationY = transform.panOffsetY
    }

    private fun startFlingLoop() {
        if (isFlingCallbackScheduled) return
        isFlingCallbackScheduled = true
        lastFlingFrameNanos = 0L
        choreographer.postFrameCallback(flingFrameCallback)
    }

    private fun stopFlingLoop() {
        if (!isFlingCallbackScheduled) return
        isFlingCallbackScheduled = false
        lastFlingFrameNanos = 0L
        choreographer.removeFrameCallback(flingFrameCallback)
    }

    private fun clearLongPressRunnable() {
        pendingLongPressRunnable?.let { mainHandler.removeCallbacks(it) }
        pendingLongPressRunnable = null
    }

    private fun sendBackspaceKey() {
        val sticky = stickyModifiers.copy()
        AndroidKeyMapper.sendVirtualKeyWithStickyModifiers(session, 0x08.toShort(), isExtended = false, sticky = sticky)
        if (sticky != stickyModifiers) {
            stickyModifiers = sticky
            onStickyModifiersConsumed?.invoke(sticky)
        }
    }

    private fun sendEnterKey() {
        val sticky = stickyModifiers.copy()
        AndroidKeyMapper.sendVirtualKeyWithStickyModifiers(session, 0x0D.toShort(), isExtended = false, sticky = sticky)
        if (sticky != stickyModifiers) {
            stickyModifiers = sticky
            onStickyModifiersConsumed?.invoke(sticky)
        }
    }

    companion object {
        private const val SENTINEL_PREFIX = " "
    }
}

private fun AndroidTouchMode.toEngineMode(): TouchInputMode = when (this) {
    AndroidTouchMode.DIRECT_TOUCH -> TouchInputMode.DIRECT_TOUCH
    AndroidTouchMode.TRACKPAD -> TouchInputMode.TRACKPAD
}

@Composable
fun StreamSurfaceView(
    session: StreamSessionManager?,
    streamWidth: Int,
    streamHeight: Int,
    touchMode: AndroidTouchMode,
    trackpadSensitivity: Float,
    stickyModifiers: AndroidStickyModifiers,
    onHostViewCreated: (RemoteStreamHostView) -> Unit,
    modifier: Modifier = Modifier,
) {
    AndroidView(
        modifier = modifier,
        factory = { ctx ->
            RemoteStreamHostView(ctx).apply {
                this.session = session
                this.streamWidth = streamWidth
                this.streamHeight = streamHeight
                this.touchMode = touchMode
                this.trackpadSensitivity = trackpadSensitivity
                this.stickyModifiers = stickyModifiers
                onHostViewCreated(this)
            }
        },
        update = { view ->
            if (view.session !== session) view.session = session
            if (view.streamWidth != streamWidth) view.streamWidth = streamWidth
            if (view.streamHeight != streamHeight) view.streamHeight = streamHeight
            if (view.touchMode != touchMode) view.touchMode = touchMode
            if (view.trackpadSensitivity != trackpadSensitivity) view.trackpadSensitivity = trackpadSensitivity
            if (view.stickyModifiers != stickyModifiers) view.stickyModifiers = stickyModifiers
        },
    )
}
