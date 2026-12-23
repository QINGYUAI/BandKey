package com.bandkey.app

import android.provider.Settings
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlin.math.min
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

enum class BkTheme(val preferenceKey: String, val title: String, val lightSystemBars: Boolean) {
    DAWN("dawn", "晨雾·清晰", true),
    NIGHT("night", "夜航·克制", false),
    BLUEPRINT("blueprint", "蓝图·精密", false);

    companion object {
        fun fromPreference(value: String?): BkTheme =
            values().firstOrNull { it.preferenceKey == value } ?: NIGHT
    }
}

private data class BkPalette(
    val background: Color,
    val background2: Color,
    val surface: Color,
    val surface2: Color,
    val field: Color,
    val text: Color,
    val muted: Color,
    val dim: Color,
    val mint: Color,
    val mintDeep: Color,
    val iris: Color,
    val amber: Color,
    val coral: Color,
    val line: Color,
    val lineStrong: Color,
    val accentInk: Color,
    val errorInk: Color,
    val accentSoft: Color,
    val good: Color
)

object Bk {
    var theme by mutableStateOf(BkTheme.NIGHT)
        private set

    fun selectTheme(value: BkTheme) {
        theme = value
    }

    private val dawnPalette = BkPalette(
        background = Color(0xFFE8EFEB), background2 = Color(0xFFF3F7F4),
        surface = Color(0xFFFBFCFA), surface2 = Color(0xFFEFF4F0),
        field = Color(0xFFF4F7F4), text = Color(0xFF17241E),
        muted = Color(0xFF64766D), dim = Color(0xFF84938B),
        mint = Color(0xFF18745A), mintDeep = Color(0xFF145B48),
        iris = Color(0xFF6558B7), amber = Color(0xFFA35E27),
        coral = Color(0xFFB5475B), line = Color(0xFFD8E2DB),
        lineStrong = Color(0xFFCAD8D0), accentInk = Color.White,
        errorInk = Color.White, accentSoft = Color(0xFFE3F2E9),
        good = Color(0xFF287759)
    )
    private val nightPalette = BkPalette(
        background = Color(0xFF0C1317), background2 = Color(0xFF10191D),
        surface = Color(0xFF121D21), surface2 = Color(0xFF19272B),
        field = Color(0xFF10191D), text = Color(0xFFEAF3EF),
        muted = Color(0xFF92A6A1), dim = Color(0xFF6F817C),
        mint = Color(0xFF62DDBD), mintDeep = Color(0xFF41B99A),
        iris = Color(0xFF8C7BFF), amber = Color(0xFFF2B978),
        coral = Color(0xFFFF6B81), line = Color(0xFF2A3B3E),
        lineStrong = Color(0xFF3A4D50), accentInk = Color(0xFF08241D),
        errorInk = Color(0xFF0C1317), accentSoft = Color(0xFF1B3934),
        good = Color(0xFF71E1BE)
    )
    private val blueprintPalette = BkPalette(
        background = Color(0xFF111A2B), background2 = Color(0xFF152138),
        surface = Color(0xFF19263D), surface2 = Color(0xFF22334F),
        field = Color(0xFF17243A), text = Color(0xFFF0F3FA),
        muted = Color(0xFFA0B1CF), dim = Color(0xFF768AAE),
        mint = Color(0xFFA5BDFF), mintDeep = Color(0xFF829EEC),
        iris = Color(0xFFB4A6FF), amber = Color(0xFFF1C47E),
        coral = Color(0xFFFF8EA6), line = Color(0xFF364865),
        lineStrong = Color(0xFF465A7A), accentInk = Color(0xFF13264C),
        errorInk = Color(0xFF311523), accentSoft = Color(0xFF293B5E),
        good = Color(0xFFA5BDFF)
    )

    private val palette: BkPalette
        get() = when (theme) {
            BkTheme.DAWN -> dawnPalette
            BkTheme.NIGHT -> nightPalette
            BkTheme.BLUEPRINT -> blueprintPalette
        }

    val Background get() = palette.background
    val Background2 get() = palette.background2
    val Surface get() = palette.surface
    val Surface2 get() = palette.surface2
    val Field get() = palette.field
    val Text get() = palette.text
    val Muted get() = palette.muted
    val Dim get() = palette.dim
    val Mint get() = palette.mint
    val MintDeep get() = palette.mintDeep
    val Iris get() = palette.iris
    val Amber get() = palette.amber
    val Coral get() = palette.coral
    val Line get() = palette.line
    val LineStrong get() = palette.lineStrong
    val AccentInk get() = palette.accentInk
    val ErrorInk get() = palette.errorInk
    val AccentSoft get() = palette.accentSoft
    val Good get() = palette.good

    /** 状态色在卡片上的柔和底色；强调绿/蓝时使用主题专属底色。 */
    fun soft(tone: Color): Color = when (tone) {
        Mint, Good -> AccentSoft
        else -> tone.copy(alpha = if (theme == BkTheme.DAWN) 0.1f else 0.13f)
    }

    /** 按压追光强度：浅色主题更克制。 */
    val spotlightAlpha: Float get() = if (theme == BkTheme.DAWN) 0.09f else 0.15f
}

/** 圆角刻度：卡片 18、按钮 16、输入 13、胶囊 999。 */
object BkRadius {
    val card = 18.dp
    val cardCompact = 16.dp
    val button = 16.dp
    val field = 13.dp
    val plate = 10.dp
    val dock = 20.dp
    val dockItem = 15.dp
    val segment = 14.dp
    val segmentItem = 10.dp
}

/** 4dp 间距刻度。 */
object BkSpace {
    val xs = 4.dp
    val sm = 8.dp
    val md = 12.dp
    val lg = 16.dp
    val xl = 20.dp
    val xxl = 24.dp
}

/** 动效刻度：只改透明度、平移、缩放，调用方需遵守 motionAllowed()。 */
object BkMotion {
    const val DurationFast = 160
    const val DurationNormal = 240
    const val RevealDuration = 320
    const val RevealStaggerMs = 45L
    val RevealRise = 14.dp
    val EaseOut = CubicBezierEasing(0.22f, 1f, 0.36f, 1f)
    val SpringFluid = spring<Float>(dampingRatio = 0.74f, stiffness = 220f)
    val SpringStretch = spring<Float>(dampingRatio = 0.5f, stiffness = 280f)
}

enum class MainTab(val label: String) {
    UNLOCK("解锁"),
    DEVICES("设备"),
    SETTINGS("设置")
}

enum class BkGlyph {
    LOCK,
    PHONE,
    DESKTOP,
    SETTINGS,
    SHIELD,
    CHECK,
    ALERT,
    CHEVRON_RIGHT,
    BACK,
    PLUS,
    CLOSE,
    KEY,
    CLOCK,
    LINK,
    BLUETOOTH,
    NFC,
    WIFI,
    TRASH,
    REFRESH,
    POWER
}

enum class NfcDialState {
    UNBOUND,
    READY,
    SCANNING,
    VERIFYING,
    REJECTED,
    UNAVAILABLE
}

@Composable
fun BandKeyTheme(theme: BkTheme, content: @Composable () -> Unit) {
    val colorScheme = if (theme == BkTheme.DAWN) {
        lightColorScheme(
            primary = Bk.Mint,
            onPrimary = Bk.AccentInk,
            secondary = Bk.Iris,
            onSecondary = Color.White,
            background = Bk.Background,
            onBackground = Bk.Text,
            surface = Bk.Surface,
            onSurface = Bk.Text,
            error = Bk.Coral,
            onError = Bk.ErrorInk
        )
    } else {
        darkColorScheme(
            primary = Bk.Mint,
            onPrimary = Bk.AccentInk,
            secondary = Bk.Iris,
            onSecondary = if (theme == BkTheme.BLUEPRINT) Bk.AccentInk else Bk.Text,
            background = Bk.Background,
            onBackground = Bk.Text,
            surface = Bk.Surface,
            onSurface = Bk.Text,
            error = Bk.Coral,
            onError = Bk.ErrorInk
        )
    }
    MaterialTheme(colorScheme = colorScheme, content = content)
}

@Composable
fun BkBackground(
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit
) {
    Box(
        modifier = modifier
            .fillMaxSize()
            .background(Bk.Surface)
    ) {
        content()
    }
}

@Composable
fun TechCard(
    modifier: Modifier = Modifier,
    padding: Dp = 16.dp,
    shape: RoundedCornerShape = RoundedCornerShape(BkRadius.card),
    spotlight: Boolean = true,
    content: @Composable ColumnScope.() -> Unit
) {
    Column(
        modifier = modifier
            .clip(shape)
            .background(Bk.Surface2)
            .border(1.dp, Bk.Line, shape)
            .drawBehind {
                // 顶部高光细线：中心向两端渐隐，提供克制的材质层级。
                drawRect(
                    brush = Brush.horizontalGradient(
                        colors = listOf(
                            Color.Transparent,
                            Bk.LineStrong.copy(alpha = 0.55f),
                            Color.Transparent
                        ),
                        startX = 0f,
                        endX = size.width
                    ),
                    topLeft = Offset.Zero,
                    size = Size(size.width, 1.5.dp.toPx())
                )
            }
            .techSpotlight(
                shape = shape,
                color = Bk.Mint,
                enabled = spotlight,
                intensity = Bk.spotlightAlpha
            )
            .padding(padding),
        content = content
    )
}

/**
 * 按压追光：手指按下处出现径向光晕并缓慢淡出；只观察事件不消费，
 * 不拦截 clickable；系统关闭动效时直接切换终态。
 */
@Composable
fun Modifier.techSpotlight(
    shape: RoundedCornerShape,
    color: Color,
    enabled: Boolean = true,
    intensity: Float = 0.14f
): Modifier {
    val motion = motionAllowed()
    val scope = rememberCoroutineScope()
    val glow = remember { Animatable(0f) }
    val pressPosition = remember { mutableStateOf(Offset.Zero) }

    return this
        .clip(shape)
        .pointerInput(enabled, color, intensity) {
            if (!enabled) {
                return@pointerInput
            }

            awaitEachGesture {
                val down = awaitFirstDown(requireUnconsumed = false)
                pressPosition.value = down.position
                scope.launch {
                    if (motion) {
                        glow.animateTo(1f, tween(BkMotion.DurationFast))
                    } else {
                        glow.snapTo(1f)
                    }
                }
                waitForUpOrCancellation()
                scope.launch {
                    if (motion) {
                        glow.animateTo(0f, tween(420))
                    } else {
                        glow.snapTo(0f)
                    }
                }
            }
        }
        .drawBehind {
            val amount = glow.value
            if (amount <= 0.01f) {
                return@drawBehind
            }

            val radius = maxOf(size.width, size.height) * 0.92f
            drawCircle(
                brush = Brush.radialGradient(
                    colors = listOf(
                        color.copy(alpha = intensity * amount),
                        color.copy(alpha = 0f)
                    ),
                    center = pressPosition.value,
                    radius = radius
                ),
                radius = radius,
                center = pressPosition.value
            )
        }
}

/**
 * 错落浮现：内容首次出现时按 index 错峰淡入并上浮 14dp。
 * 由 AnimatedContent 切换进入的新页面会重新播放；关闭动效时直接显示终态。
 */
@Composable
fun Modifier.revealIn(index: Int): Modifier {
    val motion = motionAllowed()
    val progress = remember { Animatable(if (motion) 0f else 1f) }
    LaunchedEffect(Unit) {
        if (!motion) {
            progress.snapTo(1f)
            return@LaunchedEffect
        }

        delay(index * BkMotion.RevealStaggerMs)
        progress.animateTo(
            1f,
            tween(BkMotion.RevealDuration, easing = BkMotion.EaseOut)
        )
    }
    return graphicsLayer {
        alpha = progress.value
        translationY = (1f - progress.value) * BkMotion.RevealRise.toPx()
    }
}

@Composable
fun StatusPill(
    text: String,
    tone: Color = Bk.Good,
    modifier: Modifier = Modifier,
    pulsing: Boolean = false
) {
    val motion = motionAllowed()
    val transition = rememberInfiniteTransition(label = "status-pulse")
    val pulse by transition.animateFloat(
        initialValue = 0.35f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(900, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse
        ),
        label = "status-dot"
    )
    val dotAlpha = if (pulsing && motion) pulse else 1f

    Row(
        modifier = modifier
            .clip(RoundedCornerShape(50))
            .background(Bk.soft(tone))
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp)
    ) {
        Box(
            modifier = Modifier
                .size(6.dp)
                .clip(CircleShape)
                .background(tone.copy(alpha = dotAlpha))
        )
        Text(
            text = text,
            color = tone,
            fontSize = 10.sp,
            fontWeight = FontWeight.SemiBold,
            maxLines = 1
        )
    }
}

@Composable
fun SegmentedControl(
    options: List<String>,
    selectedIndex: Int,
    onSelect: (Int) -> Unit,
    modifier: Modifier = Modifier
) {
    val motion = motionAllowed()
    val count = options.size.coerceAtLeast(1)
    val position = remember { Animatable(selectedIndex.toFloat()) }
    val stretch = remember { Animatable(1f) }
    var lastIndex by remember { mutableStateOf(selectedIndex) }
    LaunchedEffect(selectedIndex) {
        if (selectedIndex == lastIndex) {
            return@LaunchedEffect
        }

        lastIndex = selectedIndex
        if (motion) {
            launch {
                stretch.snapTo(1.12f)
                stretch.animateTo(1f, BkMotion.SpringStretch)
            }
            position.animateTo(selectedIndex.toFloat(), BkMotion.SpringFluid)
        } else {
            position.snapTo(selectedIndex.toFloat())
            stretch.snapTo(1f)
        }
    }

    val shape = RoundedCornerShape(BkRadius.segment)
    Box(
        modifier = modifier
            .clip(shape)
            .background(Bk.Field)
            .border(1.dp, Bk.Line, shape)
            .drawBehind {
                val pad = 4.dp.toPx()
                val gap = 4.dp.toPx()
                val cell = (size.width - pad * 2f - gap * (count - 1)) / count
                if (cell <= 0f) {
                    return@drawBehind
                }

                val center = pad + position.value * (cell + gap) + cell / 2f
                val width = cell * stretch.value
                val corner = CornerRadius(BkRadius.segmentItem.toPx())
                drawRoundRect(
                    color = Bk.Surface,
                    topLeft = Offset(center - width / 2f, pad),
                    size = Size(width, size.height - pad * 2f),
                    cornerRadius = corner
                )
                drawRoundRect(
                    color = Bk.Line,
                    topLeft = Offset(center - width / 2f, pad),
                    size = Size(width, size.height - pad * 2f),
                    cornerRadius = corner,
                    style = Stroke(width = 1.dp.toPx())
                )
            }
            .padding(4.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(4.dp)
        ) {
            options.forEachIndexed { index, label ->
                val selected = index == selectedIndex
                val content by animateColorAsState(
                    targetValue = if (selected) Bk.Text else Bk.Muted,
                    animationSpec = tween(BkMotion.DurationFast),
                    label = "segment-text"
                )
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .clip(RoundedCornerShape(BkRadius.segmentItem))
                        .clickable { onSelect(index) }
                        .padding(vertical = 9.dp),
                    contentAlignment = Alignment.Center
                ) {
                    Text(
                        text = label,
                        color = content,
                        fontSize = 12.sp,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                        maxLines = 1
                    )
                }
            }
        }
    }
}

@Composable
fun TrustDial(
    channelReady: Boolean,
    identityReady: Boolean,
    credentialReady: Boolean,
    busy: Boolean,
    statusLabel: String,
    title: String,
    subtitle: String,
    modifier: Modifier = Modifier
) {
    val motion = motionAllowed()
    val channel by animateFloatAsState(
        targetValue = if (channelReady) 1f else 0f,
        animationSpec = spring(dampingRatio = 0.72f, stiffness = 150f),
        label = "channel-arc"
    )
    val identity by animateFloatAsState(
        targetValue = if (identityReady) 1f else 0f,
        animationSpec = spring(dampingRatio = 0.72f, stiffness = 150f),
        label = "identity-arc"
    )
    val credential by animateFloatAsState(
        targetValue = if (credentialReady) 1f else 0f,
        animationSpec = spring(dampingRatio = 0.72f, stiffness = 150f),
        label = "credential-arc"
    )
    val transition = rememberInfiniteTransition(label = "dial-motion")
    val rotation by transition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(
            animation = tween(1800, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "dial-rotation"
    )
    val breath by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(2400, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse
        ),
        label = "dial-breath"
    )
    val readied = channelReady && identityReady && credentialReady

    Box(modifier = modifier, contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize()) {
            val diameter = size.minDimension
            val stroke = (diameter * 0.012f).coerceAtLeast(2.dp.toPx())
            val arcRadius = diameter * 0.385f
            val arcSide = arcRadius * 2f
            val arcTopLeft = Offset(center.x - arcRadius, center.y - arcRadius)

            if (motion && (readied || busy)) {
                drawCircle(
                    color = Bk.Mint.copy(alpha = 0.035f + breath * 0.035f),
                    radius = diameter * (0.465f + breath * 0.012f),
                    style = Stroke(width = 1.dp.toPx())
                )
            }

            repeat(60) { index ->
                val angle = Math.toRadians((index * 6.0) - 90.0)
                val major = index % 5 == 0
                val inner = diameter * if (major) 0.442f else 0.452f
                val outer = diameter * 0.462f
                drawLine(
                    color = Color.White.copy(alpha = if (major) 0.16f else 0.065f),
                    start = Offset(
                        center.x + kotlin.math.cos(angle).toFloat() * inner,
                        center.y + kotlin.math.sin(angle).toFloat() * inner
                    ),
                    end = Offset(
                        center.x + kotlin.math.cos(angle).toFloat() * outer,
                        center.y + kotlin.math.sin(angle).toFloat() * outer
                    ),
                    strokeWidth = if (major) 1.3.dp.toPx() else 0.8.dp.toPx(),
                    cap = StrokeCap.Round
                )
            }

            val arcs = listOf(
                Triple(-90f, channel, Bk.Mint),
                Triple(30f, identity, Bk.Iris),
                Triple(150f, credential, Bk.Mint.copy(alpha = 0.58f))
            )
            arcs.forEach { (start, progress, color) ->
                drawArc(
                    color = Color.White.copy(alpha = 0.055f),
                    startAngle = start,
                    sweepAngle = 70f,
                    useCenter = false,
                    topLeft = arcTopLeft,
                    size = Size(arcSide, arcSide),
                    style = Stroke(width = stroke, cap = StrokeCap.Round)
                )
                if (progress > 0.01f) {
                    drawArc(
                        color = color,
                        startAngle = start,
                        sweepAngle = 70f * progress,
                        useCenter = false,
                        topLeft = arcTopLeft,
                        size = Size(arcSide, arcSide),
                        style = Stroke(width = stroke, cap = StrokeCap.Round)
                    )
                }
            }

            if (busy && motion) {
                drawArc(
                    color = Bk.Mint.copy(alpha = 0.8f),
                    startAngle = rotation,
                    sweepAngle = 58f,
                    useCenter = false,
                    topLeft = Offset(center.x - diameter * 0.315f, center.y - diameter * 0.315f),
                    size = Size(diameter * 0.63f, diameter * 0.63f),
                    style = Stroke(width = 1.4.dp.toPx(), cap = StrokeCap.Round)
                )
            }

            drawCircle(
                brush = Brush.radialGradient(
                    colors = listOf(
                        Bk.Surface2.copy(alpha = 0.92f),
                        Bk.Field.copy(alpha = 0.98f)
                    ),
                    center = center,
                    radius = diameter * 0.32f
                ),
                radius = diameter * 0.32f
            )
            drawCircle(
                color = Color.White.copy(alpha = 0.055f),
                radius = diameter * 0.32f,
                style = Stroke(width = 1.dp.toPx())
            )
        }

        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(6.dp),
            modifier = Modifier.padding(horizontal = 58.dp)
        ) {
            Text(
                text = statusLabel,
                color = if (busy) Bk.Amber else if (readied) Bk.Mint else Bk.Iris,
                fontSize = 9.sp,
                fontWeight = FontWeight.Bold,
                letterSpacing = 3.2.sp,
                maxLines = 1
            )
            Text(
                text = title,
                color = Bk.Text,
                fontSize = 20.sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                maxLines = 2
            )
            Text(
                text = subtitle,
                color = Bk.Muted,
                fontSize = 9.sp,
                lineHeight = 13.sp,
                letterSpacing = 0.7.sp,
                textAlign = TextAlign.Center,
                maxLines = 2
            )
        }
    }
}

@Composable
fun NfcTapDial(
    state: NfcDialState,
    statusLabel: String,
    modifier: Modifier = Modifier
) {
    val motion = motionAllowed()
    val transition = rememberInfiniteTransition(label = "nfc-dial")
    val pulse by transition.animateFloat(
        initialValue = 0f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(2600, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "nfc-pulse"
    )
    val sweep by transition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(
            animation = tween(1800, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "nfc-sweep"
    )
    val tone = when (state) {
        NfcDialState.READY -> Bk.Mint
        NfcDialState.SCANNING -> Bk.Amber
        NfcDialState.VERIFYING -> Bk.Mint
        NfcDialState.REJECTED -> Bk.Coral
        NfcDialState.UNBOUND,
        NfcDialState.UNAVAILABLE -> Bk.Dim
    }
    val active = state == NfcDialState.SCANNING || state == NfcDialState.VERIFYING

    Box(modifier = modifier, contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize()) {
            val diameter = size.minDimension
            drawCircle(
                color = tone.copy(alpha = if (state == NfcDialState.UNAVAILABLE) 0.04f else 0.09f),
                radius = diameter * 0.36f
            )
            drawCircle(
                color = tone.copy(alpha = 0.22f),
                radius = diameter * 0.36f,
                style = Stroke(width = 1.dp.toPx())
            )

            if (motion && active) {
                repeat(3) { index ->
                    val phase = (pulse + index / 3f) % 1f
                    drawCircle(
                        color = tone.copy(alpha = (1f - phase) * 0.16f),
                        radius = diameter * (0.28f + phase * 0.2f),
                        style = Stroke(width = 1.dp.toPx())
                    )
                }
            }

            if (motion && state == NfcDialState.VERIFYING) {
                drawArc(
                    color = tone.copy(alpha = 0.72f),
                    startAngle = sweep,
                    sweepAngle = 76f,
                    useCenter = false,
                    topLeft = Offset(
                        center.x - diameter * 0.355f,
                        center.y - diameter * 0.355f
                    ),
                    size = Size(diameter * 0.71f, diameter * 0.71f),
                    style = Stroke(width = 1.4.dp.toPx(), cap = StrokeCap.Round)
                )
            }

            val cardWidth = diameter * 0.3f
            val cardHeight = diameter * 0.19f
            val left = center.x - cardWidth / 2f - diameter * 0.035f
            val top = center.y - cardHeight / 2f
            val cardTopLeft = Offset(left, top)
            val cardSize = Size(cardWidth, cardHeight)
            drawRoundRect(
                color = Bk.Surface,
                topLeft = cardTopLeft,
                size = cardSize,
                cornerRadius = CornerRadius(diameter * 0.032f)
            )
            drawRoundRect(
                color = tone.copy(alpha = if (state == NfcDialState.UNAVAILABLE) 0.16f else 0.5f),
                topLeft = cardTopLeft,
                size = cardSize,
                cornerRadius = CornerRadius(diameter * 0.032f),
                style = Stroke(width = 1.1.dp.toPx())
            )
            drawRoundRect(
                color = tone.copy(alpha = if (state == NfcDialState.UNAVAILABLE) 0.12f else 0.72f),
                topLeft = Offset(left + cardWidth * 0.12f, top + cardHeight * 0.24f),
                size = Size(cardWidth * 0.2f, cardHeight * 0.26f),
                cornerRadius = CornerRadius(diameter * 0.006f)
            )
            drawLine(
                color = tone.copy(alpha = 0.34f),
                start = Offset(left + cardWidth * 0.12f, top + cardHeight * 0.66f),
                end = Offset(left + cardWidth * 0.4f, top + cardHeight * 0.66f),
                strokeWidth = 1.dp.toPx(),
                cap = StrokeCap.Round
            )

            val waveCenter = Offset(left + cardWidth + diameter * 0.012f, center.y)
            repeat(3) { index ->
                val spread = diameter * (0.035f + index * 0.026f)
                drawArc(
                    color = tone.copy(alpha = 0.7f - index * 0.16f),
                    startAngle = -52f,
                    sweepAngle = 104f,
                    useCenter = false,
                    topLeft = Offset(waveCenter.x, waveCenter.y - spread),
                    size = Size(spread * 2f, spread * 2f),
                    style = Stroke(
                        width = (1.3f - index * 0.2f).dp.toPx(),
                        cap = StrokeCap.Round
                    )
                )
            }

            if (state == NfcDialState.UNBOUND) {
                drawLine(
                    color = tone.copy(alpha = 0.75f),
                    start = Offset(center.x, center.y - diameter * 0.045f),
                    end = Offset(center.x, center.y + diameter * 0.045f),
                    strokeWidth = 1.5.dp.toPx(),
                    cap = StrokeCap.Round
                )
                drawLine(
                    color = tone.copy(alpha = 0.75f),
                    start = Offset(center.x - diameter * 0.045f, center.y),
                    end = Offset(center.x + diameter * 0.045f, center.y),
                    strokeWidth = 1.5.dp.toPx(),
                    cap = StrokeCap.Round
                )
            }

            if (state == NfcDialState.REJECTED) {
                val badgeCenter = Offset(
                    center.x + diameter * 0.15f,
                    center.y - diameter * 0.12f
                )
                drawCircle(Bk.Coral.copy(alpha = 0.15f), diameter * 0.045f, badgeCenter)
                drawLine(
                    Bk.Coral,
                    Offset(badgeCenter.x - diameter * 0.016f, badgeCenter.y - diameter * 0.016f),
                    Offset(badgeCenter.x + diameter * 0.016f, badgeCenter.y + diameter * 0.016f),
                    strokeWidth = 1.4.dp.toPx(),
                    cap = StrokeCap.Round
                )
                drawLine(
                    Bk.Coral,
                    Offset(badgeCenter.x + diameter * 0.016f, badgeCenter.y - diameter * 0.016f),
                    Offset(badgeCenter.x - diameter * 0.016f, badgeCenter.y + diameter * 0.016f),
                    strokeWidth = 1.4.dp.toPx(),
                    cap = StrokeCap.Round
                )
            }

            if (state == NfcDialState.UNAVAILABLE) {
                drawLine(
                    color = Bk.Dim.copy(alpha = 0.72f),
                    start = Offset(center.x - diameter * 0.16f, center.y - diameter * 0.16f),
                    end = Offset(center.x + diameter * 0.16f, center.y + diameter * 0.16f),
                    strokeWidth = 1.4.dp.toPx(),
                    cap = StrokeCap.Round
                )
            }
        }

        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .padding(bottom = 22.dp)
        ) {
            Text(
                text = statusLabel,
                color = tone,
                fontSize = 10.sp,
                fontWeight = FontWeight.SemiBold
            )
        }
    }
}

data class RailItem(
    val label: String,
    val value: String,
    val meta: String = "",
    val tone: Color,
    val pulsing: Boolean = false,
    val glyph: BkGlyph? = null
)

@Composable
fun StatusRail(
    items: List<RailItem>,
    modifier: Modifier = Modifier
) {
    Column(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(18.dp))
            .background(Bk.Surface2)
            .border(1.dp, Bk.Line, RoundedCornerShape(18.dp))
    ) {
        items.forEachIndexed { index, item ->
            val motion = motionAllowed()
            val transition = rememberInfiniteTransition(label = "rail-${item.label}")
            val pulse by transition.animateFloat(
                initialValue = 0.45f,
                targetValue = 1f,
                animationSpec = infiniteRepeatable(
                    animation = tween(900, easing = FastOutSlowInEasing),
                    repeatMode = RepeatMode.Reverse
                ),
                label = "rail-dot"
            )
            val tint = if (item.pulsing && motion) item.tone.copy(alpha = pulse) else item.tone
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 14.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                if (item.glyph != null) {
                    BkIcon(
                        glyph = item.glyph,
                        tint = tint,
                        modifier = Modifier.size(16.dp)
                    )
                } else {
                    Box(
                        Modifier
                            .size(6.dp)
                            .clip(CircleShape)
                            .background(tint)
                    )
                }
                Spacer(Modifier.width(10.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = item.label,
                        color = Bk.Muted,
                        fontSize = 11.sp
                    )
                    if (item.meta.isNotBlank()) {
                        Spacer(Modifier.height(2.dp))
                        Text(
                            text = item.meta,
                            color = Bk.Dim,
                            fontSize = 9.sp
                        )
                    }
                }
                Text(
                    text = item.value,
                    color = item.tone,
                    fontSize = 12.sp,
                    fontWeight = FontWeight.SemiBold,
                    textAlign = TextAlign.End
                )
            }
            if (index < items.lastIndex) {
                Box(
                    Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 14.dp)
                        .height(1.dp)
                        .background(Bk.Line)
                )
            }
        }
    }
}

@Composable
fun PrimaryAction(
    text: String,
    enabled: Boolean,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    secondaryText: String? = null,
    busy: Boolean = false,
    glyph: BkGlyph? = BkGlyph.LOCK,
    tone: Color = Bk.Mint
) {
    val interaction = remember { MutableInteractionSource() }
    val pressed by interaction.collectIsPressedAsState()
    val scale by animateFloatAsState(
        targetValue = if (pressed && enabled) 0.965f else 1f,
        animationSpec = spring(dampingRatio = 0.52f, stiffness = 760f),
        label = "action-scale"
    )
    val motion = motionAllowed()
    val transition = rememberInfiniteTransition(label = "action-spinner")
    val rotation by transition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(
            animation = tween(850, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "action-rotation"
    )
    val fill = if (enabled || busy) tone else Bk.Surface2

    Box(
        modifier = modifier
            .heightIn(min = 56.dp)
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .clip(RoundedCornerShape(BkRadius.button))
            .background(fill)
            .clickable(
                interactionSource = interaction,
                indication = null,
                enabled = enabled && !busy,
                onClick = onClick
            )
            .techSpotlight(
                shape = RoundedCornerShape(BkRadius.button),
                color = Bk.AccentInk,
                enabled = enabled && !busy,
                intensity = 0.22f
            )
            .padding(horizontal = 18.dp, vertical = 10.dp),
        contentAlignment = Alignment.Center
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp)
        ) {
            if (busy) {
                Canvas(Modifier.size(18.dp)) {
                    drawArc(
                        color = Bk.AccentInk.copy(alpha = 0.28f),
                        startAngle = 0f,
                        sweepAngle = 360f,
                        useCenter = false,
                        style = Stroke(width = 2.2.dp.toPx(), cap = StrokeCap.Round)
                    )
                    drawArc(
                        color = Bk.AccentInk.copy(alpha = 0.78f),
                        startAngle = if (motion) rotation else -90f,
                        sweepAngle = 110f,
                        useCenter = false,
                        style = Stroke(width = 2.2.dp.toPx(), cap = StrokeCap.Round)
                    )
                }
            } else if (glyph != null) {
                BkIcon(
                    glyph = glyph,
                    tint = if (enabled) Bk.AccentInk.copy(alpha = 0.86f) else Bk.Dim,
                    modifier = Modifier.size(18.dp)
                )
            }
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Text(
                    text = text,
                    color = if (enabled || busy) Bk.AccentInk else Bk.Dim,
                    fontSize = 15.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1
                )
                if (secondaryText != null) {
                    Text(
                        text = secondaryText,
                        color = if (enabled || busy) {
                            Bk.AccentInk.copy(alpha = 0.62f)
                        } else {
                            Bk.Dim.copy(alpha = 0.72f)
                        },
                        fontSize = 10.sp,
                        maxLines = 1
                    )
                }
            }
        }
    }
}

@Composable
fun SecondaryAction(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    tone: Color = Bk.Muted,
    glyph: BkGlyph? = null
) {
    Row(
        modifier = modifier
            .heightIn(min = 46.dp)
            .clip(RoundedCornerShape(14.dp))
            .background(Bk.Surface)
            .border(1.dp, Bk.Line, RoundedCornerShape(14.dp))
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center
    ) {
        if (glyph != null) {
            BkIcon(
                glyph = glyph,
                tint = if (enabled) tone else Bk.Dim,
                modifier = Modifier.size(16.dp)
            )
            Spacer(Modifier.width(8.dp))
        }
        Text(
            text = text,
            color = if (enabled) tone else Bk.Dim,
            fontSize = 12.sp,
            fontWeight = FontWeight.SemiBold,
            textAlign = TextAlign.Center
        )
    }
}

@Composable
fun IconAction(
    glyph: BkGlyph,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    tint: Color = Bk.Muted,
    enabled: Boolean = true
) {
    Box(
        modifier = modifier
            .size(40.dp)
            .clip(CircleShape)
            .background(Bk.Surface)
            .border(1.dp, Bk.Line, CircleShape)
            .clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center
    ) {
        BkIcon(
            glyph = glyph,
            tint = if (enabled) tint else Bk.Dim,
            modifier = Modifier.size(18.dp)
        )
    }
}

@Composable
fun BottomNav(
    selected: MainTab,
    onSelect: (MainTab) -> Unit,
    modifier: Modifier = Modifier
) {
    val motion = motionAllowed()
    val tabs = MainTab.entries
    val count = tabs.size
    val selectedIndex = tabs.indexOf(selected).coerceAtLeast(0)
    val position = remember { Animatable(selectedIndex.toFloat()) }
    val stretch = remember { Animatable(1f) }
    var lastIndex by remember { mutableStateOf(selectedIndex) }
    LaunchedEffect(selectedIndex) {
        if (selectedIndex == lastIndex) {
            return@LaunchedEffect
        }

        lastIndex = selectedIndex
        if (motion) {
            launch {
                stretch.snapTo(1.14f)
                stretch.animateTo(1f, BkMotion.SpringStretch)
            }
            position.animateTo(selectedIndex.toFloat(), BkMotion.SpringFluid)
        } else {
            position.snapTo(selectedIndex.toFloat())
            stretch.snapTo(1f)
        }
    }

    val shape = RoundedCornerShape(BkRadius.dock)
    Box(
        modifier = modifier
            .clip(shape)
            .background(Bk.Surface2)
            .border(
                1.dp,
                Brush.verticalGradient(listOf(Bk.LineStrong, Bk.Line)),
                shape
            )
            .drawBehind {
                val pad = 5.dp.toPx()
                val gap = 4.dp.toPx()
                val cell = (size.width - pad * 2f - gap * (count - 1)) / count
                if (cell <= 0f) {
                    return@drawBehind
                }

                val center = pad + position.value * (cell + gap) + cell / 2f
                val width = cell * stretch.value
                val corner = CornerRadius(BkRadius.dockItem.toPx())
                drawRoundRect(
                    color = Bk.AccentSoft,
                    topLeft = Offset(center - width / 2f, pad),
                    size = Size(width, size.height - pad * 2f),
                    cornerRadius = corner
                )
                drawRoundRect(
                    color = Bk.Mint.copy(alpha = 0.22f),
                    topLeft = Offset(center - width / 2f, pad),
                    size = Size(width, size.height - pad * 2f),
                    cornerRadius = corner,
                    style = Stroke(width = 1.dp.toPx())
                )
            }
            .padding(5.dp)
    ) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(4.dp)
        ) {
            tabs.forEach { tab ->
                val active = tab == selected
                val content by animateColorAsState(
                    targetValue = if (active) Bk.Mint else Bk.Muted,
                    animationSpec = tween(BkMotion.DurationFast),
                    label = "nav-content"
                )
                Column(
                    modifier = Modifier
                        .weight(1f)
                        .clip(RoundedCornerShape(BkRadius.dockItem))
                        .clickable { onSelect(tab) }
                        .padding(vertical = 9.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(4.dp)
                ) {
                    BkIcon(
                        glyph = when (tab) {
                            MainTab.UNLOCK -> BkGlyph.LOCK
                            MainTab.DEVICES -> BkGlyph.PHONE
                            MainTab.SETTINGS -> BkGlyph.SETTINGS
                        },
                        tint = content,
                        modifier = Modifier.size(18.dp)
                    )
                    Text(
                        text = tab.label,
                        color = content,
                        fontSize = 10.sp,
                        fontWeight = if (active) FontWeight.Bold else FontWeight.Medium
                    )
                }
            }
        }
    }
}

@Composable
fun TechTextField(
    value: String,
    onValueChange: (String) -> Unit,
    label: String,
    modifier: Modifier = Modifier,
    placeholder: String = "",
    singleLine: Boolean = true,
    keyboardOptions: KeyboardOptions = KeyboardOptions.Default,
    trailingText: String? = null,
    enabled: Boolean = true
) {
    var focused by remember { mutableStateOf(false) }
    val border by animateColorAsState(
        targetValue = if (focused) Bk.Mint.copy(alpha = 0.5f) else Bk.Line,
        animationSpec = tween(160),
        label = "field-border"
    )

    Column(modifier = modifier) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(bottom = 7.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                text = label,
                color = Bk.Muted,
                fontSize = 10.sp,
                modifier = Modifier.weight(1f)
            )
            if (trailingText != null) {
                Text(
                    text = trailingText,
                    color = Bk.Dim,
                    fontSize = 9.sp
                )
            }
        }
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(12.dp))
                .background(Bk.Field)
                .border(1.dp, border, RoundedCornerShape(12.dp))
                .padding(horizontal = 14.dp, vertical = 13.dp)
        ) {
            BasicTextField(
                value = value,
                onValueChange = onValueChange,
                enabled = enabled,
                singleLine = singleLine,
                textStyle = TextStyle(
                    color = if (enabled) Bk.Text else Bk.Dim,
                    fontSize = 13.sp,
                    lineHeight = 19.sp
                ),
                cursorBrush = SolidColor(Bk.Mint),
                keyboardOptions = keyboardOptions,
                modifier = Modifier
                    .fillMaxWidth()
                    .onFocusChanged { focused = it.isFocused },
                decorationBox = { inner ->
                    Box {
                        if (value.isEmpty() && placeholder.isNotEmpty()) {
                            Text(
                                text = placeholder,
                                color = Bk.Dim,
                                fontSize = 13.sp,
                                maxLines = if (singleLine) 1 else 3
                            )
                        }
                        inner()
                    }
                }
            )
        }
    }
}

@Composable
fun SettingCard(
    title: String,
    modifier: Modifier = Modifier,
    subtitle: String? = null,
    statusText: String? = null,
    statusTone: Color = Bk.Mint,
    content: @Composable ColumnScope.() -> Unit
) {
    TechCard(modifier = modifier) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.Top
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = title,
                    color = Bk.Text,
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Bold
                )
                if (subtitle != null) {
                    Spacer(Modifier.height(4.dp))
                    Text(
                        text = subtitle,
                        color = Bk.Muted,
                        fontSize = 11.sp,
                        lineHeight = 16.sp
                    )
                }
            }
            if (statusText != null) {
                Spacer(Modifier.width(10.dp))
                StatusPill(text = statusText, tone = statusTone)
            }
        }
        Spacer(Modifier.height(12.dp))
        content()
    }
}

@Composable
fun InfoRow(
    label: String,
    value: String,
    modifier: Modifier = Modifier,
    valueColor: Color = Bk.Text,
    mono: Boolean = false,
    valueSize: Int = 11
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .padding(vertical = 4.dp),
        verticalAlignment = Alignment.Top
    ) {
        Text(
            text = label,
            color = Bk.Muted,
            fontSize = 11.sp,
            modifier = Modifier.weight(1f)
        )
        Spacer(Modifier.width(12.dp))
        Text(
            text = value,
            color = valueColor,
            fontSize = valueSize.sp,
            fontWeight = FontWeight.Medium,
            fontFamily = if (mono) FontFamily.Monospace else FontFamily.Default,
            textAlign = TextAlign.End,
            modifier = Modifier.weight(2f)
        )
    }
}

@Composable
fun OtpInput(
    value: String,
    onValueChange: (String) -> Unit,
    modifier: Modifier = Modifier,
    enabled: Boolean = true,
    error: Boolean = false
) {
    val focusRequester = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val motion = motionAllowed()
    val transition = rememberInfiniteTransition(label = "otp-cursor")
    val cursorAlpha by transition.animateFloat(
        initialValue = 0.15f,
        targetValue = 1f,
        animationSpec = infiniteRepeatable(
            animation = tween(500, easing = FastOutSlowInEasing),
            repeatMode = RepeatMode.Reverse
        ),
        label = "otp-cursor-alpha"
    )

    LaunchedEffect(enabled) {
        if (enabled) {
            delay(180)
            runCatching { focusRequester.requestFocus() }
            keyboard?.show()
        }
    }

    Box(modifier = modifier) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(7.dp)
        ) {
            repeat(6) { index ->
                val filled = index < value.length
                val focused = index == value.length.coerceAtMost(5) && enabled
                val scale by animateFloatAsState(
                    targetValue = if (filled) 1f else 0.9f,
                    animationSpec = spring(dampingRatio = 0.55f, stiffness = 520f),
                    label = "otp-slot-$index"
                )
                val slotBorder by animateColorAsState(
                    targetValue = when {
                        error -> Bk.Coral.copy(alpha = 0.7f)
                        focused -> Bk.Mint.copy(alpha = 0.64f)
                        filled -> Bk.Mint.copy(alpha = 0.3f)
                        else -> Bk.Line
                    },
                    animationSpec = tween(160),
                    label = "otp-border-$index"
                )
                Box(
                    modifier = Modifier
                        .weight(1f)
                        .height(58.dp)
                        .clip(RoundedCornerShape(13.dp))
                        .background(if (filled) Bk.Surface2 else Bk.Field)
                        .border(1.dp, slotBorder, RoundedCornerShape(13.dp))
                        .graphicsLayer {
                            scaleX = scale
                            scaleY = scale
                        },
                    contentAlignment = Alignment.Center
                ) {
                    if (filled) {
                        Text(
                            text = value[index].toString(),
                            color = Bk.Text,
                            fontSize = 23.sp,
                            fontWeight = FontWeight.Bold,
                            fontFamily = FontFamily.Monospace
                        )
                    } else if (focused && motion) {
                        Box(
                            Modifier
                                .width(2.dp)
                                .height(20.dp)
                                .clip(RoundedCornerShape(2.dp))
                                .background(Bk.Mint.copy(alpha = cursorAlpha))
                        )
                    }
                }
            }
        }

        BasicTextField(
            value = value,
            onValueChange = {
                if (enabled) {
                    onValueChange(it.filter(Char::isDigit).take(6))
                }
            },
            enabled = enabled,
            keyboardOptions = KeyboardOptions(
                keyboardType = KeyboardType.NumberPassword,
                imeAction = ImeAction.Done
            ),
            textStyle = TextStyle(color = Color.Transparent, fontSize = 1.sp),
            cursorBrush = SolidColor(Color.Transparent),
            modifier = Modifier
                .matchParentSize()
                .alpha(0.01f)
                .focusRequester(focusRequester)
        )
    }
}

@Composable
fun CountdownBar(
    totalSeconds: Int,
    remainingSeconds: Int,
    modifier: Modifier = Modifier
) {
    val ratio = (remainingSeconds.toFloat() / totalSeconds.coerceAtLeast(1)).coerceIn(0f, 1f)
    val animatedRatio by animateFloatAsState(
        targetValue = ratio,
        animationSpec = tween(440, easing = LinearEasing),
        label = "countdown-ratio"
    )
    val urgent = remainingSeconds <= 60
    val tone by animateColorAsState(
        targetValue = if (urgent) Bk.Amber else Bk.Mint,
        animationSpec = tween(240),
        label = "countdown-tone"
    )

    Column(modifier = modifier.fillMaxWidth()) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                text = if (remainingSeconds == 0) "PIN 已过期" else "配对有效期",
                color = if (urgent) Bk.Amber else Bk.Muted,
                fontSize = 10.sp,
                modifier = Modifier.weight(1f)
            )
            Text(
                text = formatDuration(remainingSeconds),
                color = tone,
                fontSize = 11.sp,
                fontWeight = FontWeight.Bold,
                fontFamily = FontFamily.Monospace,
                letterSpacing = 0.6.sp
            )
            Text(
                text = " / ${formatDuration(totalSeconds)}",
                color = Bk.Dim,
                fontSize = 9.sp,
                fontFamily = FontFamily.Monospace
            )
        }
        Spacer(Modifier.height(8.dp))
        Box(
            modifier = Modifier
                .fillMaxWidth()
                .height(4.dp)
                .clip(RoundedCornerShape(2.dp))
                .background(Bk.Line)
        ) {
            Box(
                modifier = Modifier
                    .fillMaxWidth(animatedRatio)
                    .height(4.dp)
                    .background(tone)
            )
        }
    }
}

@Composable
fun SuccessRing(
    modifier: Modifier = Modifier
) {
    val progress = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        progress.animateTo(1f, tween(650, easing = FastOutSlowInEasing))
    }

    Canvas(modifier = modifier) {
        val diameter = size.minDimension
        val stroke = 2.dp.toPx()
        drawCircle(
            color = Bk.AccentSoft,
            radius = diameter * 0.34f
        )
        drawArc(
            color = Bk.Mint,
            startAngle = -90f,
            sweepAngle = 360f * progress.value,
            useCenter = false,
            topLeft = Offset(diameter * 0.16f, diameter * 0.16f),
            size = Size(diameter * 0.68f, diameter * 0.68f),
            style = Stroke(width = stroke, cap = StrokeCap.Round)
        )

        val checkAlpha = ((progress.value - 0.42f) / 0.58f).coerceIn(0f, 1f)
        if (checkAlpha > 0f) {
            val checkPath = Path().apply {
                moveTo(diameter * 0.365f, diameter * 0.51f)
                lineTo(diameter * 0.465f, diameter * 0.61f)
                lineTo(diameter * 0.65f, diameter * 0.405f)
            }
            drawPath(
                path = checkPath,
                color = Bk.Mint.copy(alpha = checkAlpha),
                style = Stroke(
                    width = 3.2.dp.toPx(),
                    cap = StrokeCap.Round,
                    join = StrokeJoin.Round
                )
            )
        }
    }
}

@Composable
fun GlyphBadge(
    glyph: BkGlyph,
    tone: Color = Bk.Mint,
    modifier: Modifier = Modifier,
    size: Dp = 42.dp
) {
    Box(
        modifier = modifier
            .size(size)
            .clip(RoundedCornerShape(size * 0.3f))
            .background(Bk.soft(tone)),
        contentAlignment = Alignment.Center
    ) {
        BkIcon(
            glyph = glyph,
            tint = tone,
            modifier = Modifier.size(size * 0.48f)
        )
    }
}

@Composable
fun DeviceRow(
    name: String,
    meta: String,
    modifier: Modifier = Modifier,
    active: Boolean = true,
    trailing: String? = null,
    onClick: (() -> Unit)? = null
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(17.dp))
            .background(if (active) Bk.Surface2 else Bk.Surface)
            .border(1.dp, Bk.Line, RoundedCornerShape(17.dp))
            .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
            .padding(13.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        GlyphBadge(
            glyph = BkGlyph.PHONE,
            tone = if (active) Bk.Mint else Bk.Muted,
            size = 42.dp
        )
        Spacer(Modifier.width(12.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = name,
                color = Bk.Text,
                fontSize = 13.sp,
                fontWeight = FontWeight.Bold,
                maxLines = 1
            )
            Spacer(Modifier.height(2.dp))
            Text(
                text = meta,
                color = Bk.Dim,
                fontSize = 9.sp,
                maxLines = 1
            )
        }
        if (trailing != null) {
            Spacer(Modifier.width(8.dp))
            StatusPill(
                text = trailing,
                tone = if (active) Bk.Mint else Bk.Muted,
                pulsing = active
            )
        }
    }
}

@Composable
fun StepCard(
    number: Int,
    title: String,
    detail: String,
    modifier: Modifier = Modifier
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(15.dp))
            .background(Bk.Surface)
            .border(1.dp, Bk.Line, RoundedCornerShape(15.dp))
            .padding(horizontal = 13.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(
            modifier = Modifier
                .size(27.dp)
                .clip(RoundedCornerShape(8.dp))
                .background(Bk.AccentSoft),
            contentAlignment = Alignment.Center
        ) {
            Text(
                text = number.toString().padStart(2, '0'),
                color = Bk.Mint,
                fontSize = 9.sp,
                fontWeight = FontWeight.Bold,
                fontFamily = FontFamily.Monospace
            )
        }
        Spacer(Modifier.width(11.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                text = title,
                color = Bk.Text,
                fontSize = 12.sp,
                fontWeight = FontWeight.SemiBold
            )
            Spacer(Modifier.height(2.dp))
            Text(
                text = detail,
                color = Bk.Muted,
                fontSize = 9.sp,
                lineHeight = 13.sp
            )
        }
    }
}

@Composable
fun SectionLabel(
    text: String,
    modifier: Modifier = Modifier,
    trailing: String? = null
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(
            text = text,
            color = Bk.Muted,
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.weight(1f)
        )
        if (trailing != null) {
            Text(
                text = trailing,
                color = Bk.Dim,
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace
            )
        }
    }
}

@Composable
fun StatusNote(
    text: String,
    modifier: Modifier = Modifier,
    tone: Color = Bk.Muted,
    glyph: BkGlyph? = null
) {
    Row(
        modifier = modifier.fillMaxWidth(),
        verticalAlignment = Alignment.Top,
        horizontalArrangement = Arrangement.spacedBy(7.dp)
    ) {
        if (glyph != null) {
            BkIcon(
                glyph = glyph,
                tint = tone,
                modifier = Modifier
                    .padding(top = 1.dp)
                    .size(13.dp)
            )
        }
        Text(
            text = text,
            color = tone,
            fontSize = 10.sp,
            lineHeight = 15.sp,
            modifier = Modifier.weight(1f)
        )
    }
}

@Composable
fun BkIcon(
    glyph: BkGlyph,
    tint: Color,
    modifier: Modifier = Modifier,
    strokeWidth: Dp = 1.65.dp
) {
    Canvas(modifier) {
        val unit = size.minDimension / 24f
        val ox = (size.width - unit * 24f) / 2f
        val oy = (size.height - unit * 24f) / 2f
        fun p(x: Float, y: Float) = Offset(ox + x * unit, oy + y * unit)
        fun s(value: Float) = value * unit
        val stroke = Stroke(
            width = strokeWidth.toPx(),
            cap = StrokeCap.Round,
            join = StrokeJoin.Round
        )

        when (glyph) {
            BkGlyph.LOCK -> {
                drawRoundRect(
                    color = tint,
                    topLeft = p(5f, 10f),
                    size = Size(s(14f), s(10f)),
                    cornerRadius = CornerRadius(s(2.2f)),
                    style = stroke
                )
                drawArc(
                    color = tint,
                    startAngle = 180f,
                    sweepAngle = 180f,
                    useCenter = false,
                    topLeft = p(8f, 4f),
                    size = Size(s(8f), s(10f)),
                    style = stroke
                )
                drawCircle(tint, radius = s(1.05f), center = p(12f, 15f))
            }
            BkGlyph.PHONE -> {
                drawRoundRect(
                    color = tint,
                    topLeft = p(7f, 3f),
                    size = Size(s(10f), s(18f)),
                    cornerRadius = CornerRadius(s(2f)),
                    style = stroke
                )
                drawLine(tint, p(10.5f, 17.5f), p(13.5f, 17.5f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.DESKTOP -> {
                drawRoundRect(
                    color = tint,
                    topLeft = p(3.5f, 4.5f),
                    size = Size(s(17f), s(12f)),
                    cornerRadius = CornerRadius(s(2f)),
                    style = stroke
                )
                drawLine(tint, p(2.5f, 20f), p(21.5f, 20f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(9f, 16.5f), p(8.2f, 20f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(15f, 16.5f), p(15.8f, 20f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.SETTINGS -> {
                drawCircle(tint, radius = s(3f), center = p(12f, 12f), style = stroke)
                drawCircle(tint, radius = s(1.1f), center = p(12f, 12f))
                repeat(8) { index ->
                    val angle = Math.toRadians(index * 45.0)
                    val cx = p(12f, 12f).x
                    val cy = p(12f, 12f).y
                    drawLine(
                        tint,
                        Offset(
                            cx + kotlin.math.cos(angle).toFloat() * s(5.2f),
                            cy + kotlin.math.sin(angle).toFloat() * s(5.2f)
                        ),
                        Offset(
                            cx + kotlin.math.cos(angle).toFloat() * s(7f),
                            cy + kotlin.math.sin(angle).toFloat() * s(7f)
                        ),
                        stroke.width,
                        StrokeCap.Round
                    )
                }
            }
            BkGlyph.SHIELD -> {
                val path = Path().apply {
                    moveTo(p(12f, 2.8f).x, p(12f, 2.8f).y)
                    lineTo(p(19f, 5.8f).x, p(19f, 5.8f).y)
                    lineTo(p(18f, 13.5f).x, p(18f, 13.5f).y)
                    lineTo(p(12f, 21f).x, p(12f, 21f).y)
                    lineTo(p(6f, 13.5f).x, p(6f, 13.5f).y)
                    lineTo(p(5f, 5.8f).x, p(5f, 5.8f).y)
                    close()
                }
                drawPath(path, tint, style = stroke)
            }
            BkGlyph.CHECK -> {
                val path = Path().apply {
                    moveTo(p(5f, 12.2f).x, p(5f, 12.2f).y)
                    lineTo(p(9.7f, 17f).x, p(9.7f, 17f).y)
                    lineTo(p(19f, 7f).x, p(19f, 7f).y)
                }
                drawPath(path, tint, style = stroke)
            }
            BkGlyph.ALERT -> {
                val path = Path().apply {
                    moveTo(p(12f, 3f).x, p(12f, 3f).y)
                    lineTo(p(22f, 20.5f).x, p(22f, 20.5f).y)
                    lineTo(p(2f, 20.5f).x, p(2f, 20.5f).y)
                    close()
                }
                drawPath(path, tint, style = stroke)
                drawLine(tint, p(12f, 9f), p(12f, 14f), stroke.width, StrokeCap.Round)
                drawCircle(tint, radius = s(0.9f), center = p(12f, 17.2f))
            }
            BkGlyph.CHEVRON_RIGHT -> {
                val path = Path().apply {
                    moveTo(p(9f, 5f).x, p(9f, 5f).y)
                    lineTo(p(16f, 12f).x, p(16f, 12f).y)
                    lineTo(p(9f, 19f).x, p(9f, 19f).y)
                }
                drawPath(path, tint, style = stroke)
            }
            BkGlyph.BACK -> {
                val path = Path().apply {
                    moveTo(p(15f, 5f).x, p(15f, 5f).y)
                    lineTo(p(8f, 12f).x, p(8f, 12f).y)
                    lineTo(p(15f, 19f).x, p(15f, 19f).y)
                }
                drawPath(path, tint, style = stroke)
            }
            BkGlyph.PLUS -> {
                drawLine(tint, p(12f, 5f), p(12f, 19f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(5f, 12f), p(19f, 12f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.CLOSE -> {
                drawLine(tint, p(6f, 6f), p(18f, 18f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(18f, 6f), p(6f, 18f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.KEY -> {
                drawCircle(tint, radius = s(3.8f), center = p(8.5f, 9f), style = stroke)
                drawLine(tint, p(11.2f, 11.7f), p(20f, 20.5f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(17f, 17.5f), p(19.5f, 15f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(19f, 19.5f), p(21.5f, 17f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.CLOCK -> {
                drawCircle(tint, radius = s(8f), center = p(12f, 12f), style = stroke)
                drawLine(tint, p(12f, 7f), p(12f, 12f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(12f, 12f), p(15.5f, 14.5f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.LINK -> {
                drawArc(
                    tint,
                    startAngle = 120f,
                    sweepAngle = 240f,
                    useCenter = false,
                    topLeft = p(3.5f, 8f),
                    size = Size(s(9f), s(9f)),
                    style = stroke
                )
                drawArc(
                    tint,
                    startAngle = -60f,
                    sweepAngle = 240f,
                    useCenter = false,
                    topLeft = p(11.5f, 8f),
                    size = Size(s(9f), s(9f)),
                    style = stroke
                )
                drawLine(tint, p(9f, 12f), p(15f, 12f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.BLUETOOTH -> {
                val path = Path().apply {
                    moveTo(p(12f, 3f).x, p(12f, 3f).y)
                    lineTo(p(12f, 21f).x, p(12f, 21f).y)
                    moveTo(p(12f, 3f).x, p(12f, 3f).y)
                    lineTo(p(17f, 7f).x, p(17f, 7f).y)
                    lineTo(p(7f, 16f).x, p(7f, 16f).y)
                    moveTo(p(12f, 21f).x, p(12f, 21f).y)
                    lineTo(p(17f, 17f).x, p(17f, 17f).y)
                    lineTo(p(7f, 8f).x, p(7f, 8f).y)
                }
                drawPath(path, tint, style = stroke)
            }
            BkGlyph.NFC -> {
                drawRoundRect(
                    color = tint,
                    topLeft = p(3f, 6f),
                    size = Size(s(13f), s(12f)),
                    cornerRadius = CornerRadius(s(2f)),
                    style = stroke
                )
                drawLine(tint, p(6f, 9.5f), p(9.5f, 9.5f), stroke.width, StrokeCap.Round)
                drawArc(
                    tint,
                    startAngle = -55f,
                    sweepAngle = 110f,
                    useCenter = false,
                    topLeft = p(16f, 7f),
                    size = Size(s(4f), s(10f)),
                    style = stroke
                )
                drawArc(
                    tint,
                    startAngle = -55f,
                    sweepAngle = 110f,
                    useCenter = false,
                    topLeft = p(19f, 4.5f),
                    size = Size(s(4f), s(15f)),
                    style = stroke
                )
            }
            BkGlyph.WIFI -> {
                drawArc(
                    tint, 225f, 90f, false, p(2f, 2f), Size(s(20f), s(20f)),
                    style = stroke
                )
                drawArc(
                    tint, 225f, 90f, false, p(5.5f, 5.5f), Size(s(13f), s(13f)),
                    style = stroke
                )
                drawArc(
                    tint, 225f, 90f, false, p(9f, 9f), Size(s(6f), s(6f)),
                    style = stroke
                )
                drawCircle(tint, radius = s(1.1f), center = p(12f, 18.5f))
            }
            BkGlyph.TRASH -> {
                drawLine(tint, p(4f, 7f), p(20f, 7f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(9f, 4f), p(15f, 4f), stroke.width, StrokeCap.Round)
                drawRoundRect(
                    tint, p(6f, 7f), Size(s(12f), s(13f)), CornerRadius(s(2f)), style = stroke
                )
                drawLine(tint, p(10f, 11f), p(10f, 16.5f), stroke.width, StrokeCap.Round)
                drawLine(tint, p(14f, 11f), p(14f, 16.5f), stroke.width, StrokeCap.Round)
            }
            BkGlyph.REFRESH -> {
                drawArc(
                    tint, -70f, 285f, false, p(3f, 3f), Size(s(18f), s(18f)),
                    style = stroke
                )
                val path = Path().apply {
                    moveTo(p(17.4f, 2.8f).x, p(17.4f, 2.8f).y)
                    lineTo(p(21f, 4.4f).x, p(21f, 4.4f).y)
                    lineTo(p(18.9f, 7.8f).x, p(18.9f, 7.8f).y)
                }
                drawPath(path, tint, style = stroke)
            }
            BkGlyph.POWER -> {
                drawArc(
                    tint, 120f, 300f, false, p(4f, 4f), Size(s(16f), s(16f)),
                    style = stroke
                )
                drawLine(tint, p(12f, 2.5f), p(12f, 11f), stroke.width, StrokeCap.Round)
            }
        }
    }
}

private fun formatDuration(totalSeconds: Int): String {
    val safe = totalSeconds.coerceAtLeast(0)
    return "%02d:%02d".format(safe / 60, safe % 60)
}

@Composable
private fun motionAllowed(): Boolean {
    val context = LocalContext.current
    return remember(context) {
        Settings.Global.getFloat(
            context.contentResolver,
            Settings.Global.ANIMATOR_DURATION_SCALE,
            1f
        ) > 0.01f
    }
}
