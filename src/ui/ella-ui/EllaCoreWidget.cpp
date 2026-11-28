#include "EllaCoreWidget.hpp"

#include "DesignTokens.hpp"

#include <QEvent>
#include <QDir>
#include <QFile>
#include <QPainter>
#include <QPainterPath>
#include <QRadialGradient>
#include <QTimer>
#include <algorithm>
#include <cmath>

namespace
{
QColor stateColor(PresentationState state)
{
    switch (state)
    {
    case PresentationState::Listening:
    case PresentationState::Transcribing:
        return EllaDesign::Color::Lavender;
    case PresentationState::Routing:
    case PresentationState::Thinking:
        return EllaDesign::Color::Accent;
    case PresentationState::Speaking:
    case PresentationState::Idle:
        return EllaDesign::Color::Lavender;
    case PresentationState::Acting:
    case PresentationState::WaitingForPermission:
        return EllaDesign::Color::Warning;
    case PresentationState::Error:
    case PresentationState::Offline:
        return EllaDesign::Color::Error;
    }
    return EllaDesign::Color::Lavender;
}

double heartbeat(double phase)
{
    const auto pulse = [](double x, double center, double width)
    {
        const auto distance = (x - center) / width;
        return std::exp(-(distance * distance));
    };
    return std::clamp(0.12 + 0.88 * pulse(phase, 0.11, 0.045) +
                          0.58 * pulse(phase, 0.24, 0.065),
                      0.0, 1.0);
}

bool runningOnBattery()
{
    const QDir supplies(QStringLiteral("/sys/class/power_supply"));
    for (const auto& name : supplies.entryList(QDir::Dirs | QDir::NoDotAndDotDot))
    {
        QFile type(supplies.filePath(name + QStringLiteral("/type")));
        if (!type.open(QIODevice::ReadOnly) || type.readAll().trimmed() != QByteArrayLiteral("Mains"))
            continue;
        QFile online(supplies.filePath(name + QStringLiteral("/online")));
        if (online.open(QIODevice::ReadOnly))
            return online.readAll().trimmed() != QByteArrayLiteral("1");
    }
    return false;
}

bool reducedMotion()
{
    const auto value = qEnvironmentVariable("ELLA_REDUCE_MOTION").toLower();
    return value == QStringLiteral("1") || value == QStringLiteral("true") ||
           value == QStringLiteral("yes");
}
} // namespace

EllaCoreWidget::EllaCoreWidget(QWidget* parent)
    : QWidget(parent), m_frameTimer(new QTimer(this))
{
    setObjectName(QStringLiteral("ellaCore"));
    setFixedSize(m_idleExtent, m_idleExtent);
    setSizePolicy(QSizePolicy::Fixed, QSizePolicy::Fixed);
    setAttribute(Qt::WA_TransparentForMouseEvents);
    setAttribute(Qt::WA_TranslucentBackground);
    m_clock.start();
    m_stateClock.start();
    m_frameTimer->setTimerType(Qt::CoarseTimer);
    connect(m_frameTimer, &QTimer::timeout, this, qOverload<>(&EllaCoreWidget::update));
    updateAnimationPolicy();
}

void EllaCoreWidget::setPresentationState(PresentationState state)
{
    if (m_state == state)
        return;
    m_state = state;
    m_stateClock.restart();
    updateAnimationPolicy();
    update();
}

void EllaCoreWidget::setCompact(bool compact)
{
    if (m_compact == compact)
        return;
    m_compact = compact;
    setFixedSize(compact ? QSize(126, 108) : QSize(m_idleExtent, m_idleExtent));
    update();
}

void EllaCoreWidget::setDisplayExtent(int extent)
{
    m_idleExtent = qBound(300, extent, 620);
    if (!m_compact)
        setFixedSize(m_idleExtent, m_idleExtent);
}

PresentationState EllaCoreWidget::presentationState() const
{
    return m_state;
}

void EllaCoreWidget::showEvent(QShowEvent* event)
{
    QWidget::showEvent(event);
    updateAnimationPolicy();
}

void EllaCoreWidget::hideEvent(QHideEvent* event)
{
    QWidget::hideEvent(event);
    m_frameTimer->stop();
}

void EllaCoreWidget::changeEvent(QEvent* event)
{
    QWidget::changeEvent(event);
    if (event->type() == QEvent::WindowStateChange || event->type() == QEvent::ActivationChange)
        updateAnimationPolicy();
}

void EllaCoreWidget::updateAnimationPolicy()
{
    if (!isVisible() || !window() || window()->isMinimized())
    {
        m_frameTimer->stop();
        return;
    }
    const auto active = window()->isActiveWindow();
    const auto highMotion = m_state != PresentationState::Idle &&
                            m_state != PresentationState::Offline &&
                            m_state != PresentationState::Error;
    const auto interval = reducedMotion() ? 250
                          : !active       ? 120
                          : highMotion    ? (runningOnBattery() ? 33 : 16)
                                          : 100;
    m_frameTimer->setInterval(interval);
    if (!m_frameTimer->isActive())
        m_frameTimer->start();
}

void EllaCoreWidget::paintEvent(QPaintEvent*)
{
    const auto seconds = reducedMotion() ? 0.35
                                         : static_cast<double>(m_clock.elapsed()) / 1000.0;
    const auto stateSeconds = static_cast<double>(m_stateClock.elapsed()) / 1000.0;
    const auto accent = stateColor(m_state);
    const auto side = static_cast<double>(qMin(width(), height()));
    const auto scale = m_compact ? side / 126.0 : side / 360.0;
    const auto center = QPointF(width() / 2.0, height() / 2.0);
    const auto speed = m_state == PresentationState::Thinking ? 1.25
                       : m_state == PresentationState::Listening ? 1.05
                       : m_state == PresentationState::Acting ? 0.88
                                                              : 0.48;
    const auto breathing = 0.5 + 0.5 * std::sin(seconds * speed * 1.65);
    const auto beat = heartbeat(std::fmod(seconds * 1.08, 1.0));
    const auto baseRadius = (m_compact ? 30.0 : 70.0) * scale;
    const auto successFlash = m_state == PresentationState::Idle
                                  ? std::max(0.0, 1.0 - stateSeconds / 0.72)
                                  : 0.0;

    QPainter painter(this);
    painter.setRenderHint(QPainter::Antialiasing);

    // A low-alpha halo gives the core depth without repainting the full window.
    QRadialGradient halo(center, baseRadius * 2.15);
    auto haloColor = accent;
    haloColor.setAlpha(31 + static_cast<int>(breathing * 13.0 + successFlash * 34.0));
    halo.setColorAt(0.0, haloColor);
    halo.setColorAt(0.55, QColor(accent.red(), accent.green(), accent.blue(), 8));
    halo.setColorAt(1.0, Qt::transparent);
    painter.setPen(Qt::NoPen);
    painter.setBrush(halo);
    painter.drawEllipse(center, baseRadius * 2.15, baseRadius * 2.15);

    for (int ring = 0; ring < 3; ++ring)
    {
        const auto phase = seconds * speed * (ring % 2 == 0 ? 1.0 : -0.72) + ring * 0.61;
        const auto listeningExpansion = m_state == PresentationState::Listening
                                            ? std::fmod(seconds * 0.34 + ring * 0.31, 1.0) *
                                                  13.0 * scale
                                            : 0.0;
        const auto radius = baseRadius * (1.0 + ring * 0.25) + breathing * 2.4 * scale +
                            listeningExpansion;
        auto ringColor = accent;
        ringColor.setAlpha(48 - ring * 9);
        QPen pen(ringColor, (ring == 0 ? 1.7 : 1.0) * scale);
        pen.setCapStyle(Qt::RoundCap);
        painter.setPen(pen);
        painter.setBrush(Qt::NoBrush);
        const QRectF arc(center.x() - radius, center.y() - radius, radius * 2.0, radius * 2.0);
        painter.drawArc(arc, static_cast<int>(phase * 16.0 * 28.0), (185 - ring * 19) * 16);
        painter.drawArc(arc, static_cast<int>((phase + 3.2) * 16.0 * 28.0), (70 + ring * 9) * 16);
    }

    const int particles = m_state == PresentationState::Acting ||
                                  m_state == PresentationState::Thinking
                              ? (m_compact ? 10 : 20)
                              : (m_compact ? 5 : 9);
    for (int i = 0; i < particles; ++i)
    {
        const auto seed = static_cast<double>(i) / particles;
        const auto angle = seed * 6.283185307 + seconds * speed * (i % 3 == 0 ? 0.34 : -0.16);
        const auto orbit = baseRadius * (0.82 + 0.72 * std::fmod(seed * 7.3, 1.0));
        const auto point = center + QPointF(std::cos(angle) * orbit, std::sin(angle) * orbit * 0.72);
        auto particle = accent;
        particle.setAlpha(38 + (i % 5) * 15);
        painter.setPen(Qt::NoPen);
        painter.setBrush(particle);
        painter.drawEllipse(point, (1.0 + (i % 3) * 0.45) * scale,
                            (1.0 + (i % 3) * 0.45) * scale);
    }

    const auto pulseAmount = m_state == PresentationState::Listening ||
                                     m_state == PresentationState::Speaking
                                 ? beat
                                 : breathing * 0.35;
    QRadialGradient core(center, baseRadius * (0.76 + pulseAmount * 0.08));
    core.setColorAt(0.0, QColor(247, 243, 255, 224));
    core.setColorAt(0.16, QColor(accent.red(), accent.green(), accent.blue(), 176));
    core.setColorAt(0.58, QColor(18, 13, 29, 244));
    core.setColorAt(1.0, QColor(accent.red(), accent.green(), accent.blue(), 12));
    painter.setPen(QPen(QColor(accent.red(), accent.green(), accent.blue(), 150), 1.2 * scale));
    painter.setBrush(core);
    painter.drawEllipse(center, baseRadius * 0.76, baseRadius * 0.76);

    QRadialGradient highlight(center - QPointF(baseRadius * 0.18, baseRadius * 0.22),
                              baseRadius * 0.42);
    highlight.setColorAt(0.0, QColor(255, 255, 255, 72));
    highlight.setColorAt(1.0, Qt::transparent);
    painter.setPen(Qt::NoPen);
    painter.setBrush(highlight);
    painter.drawEllipse(center, baseRadius * 0.69, baseRadius * 0.69);

    if (m_state == PresentationState::Listening || m_state == PresentationState::Speaking)
    {
        QPainterPath line;
        const auto width = baseRadius * 0.9;
        for (int x = 0; x <= 48; ++x)
        {
            const auto normalized = static_cast<double>(x) / 48.0;
            const auto wave = std::sin(normalized * 18.0 + seconds * 7.0) *
                              (0.22 + beat * 0.78) * baseRadius * 0.17;
            const auto point = QPointF(center.x() - width / 2.0 + normalized * width,
                                       center.y() + wave);
            x == 0 ? line.moveTo(point) : line.lineTo(point);
        }
        painter.setPen(QPen(QColor(accent.red(), accent.green(), accent.blue(), 220),
                            1.7 * scale, Qt::SolidLine, Qt::RoundCap));
        painter.setBrush(Qt::NoBrush);
        painter.drawPath(line);
    }
}
