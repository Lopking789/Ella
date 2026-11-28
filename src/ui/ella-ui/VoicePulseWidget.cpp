#include "VoicePulseWidget.hpp"

#include "DesignTokens.hpp"

#include <QPainter>
#include <QPainterPath>
#include <QTimer>
#include <algorithm>
#include <cmath>

namespace
{
double heartbeat(double phase)
{
    const auto pulse = [](double x, double center, double width)
    {
        const auto distance = (x - center) / width;
        return std::exp(-(distance * distance));
    };
    return std::clamp(0.16 + 0.84 * pulse(phase, 0.12, 0.055) + 0.52 * pulse(phase, 0.27, 0.075),
                      0.0, 1.0);
}
} // namespace

VoicePulseWidget::VoicePulseWidget(QWidget* parent)
    : QWidget(parent), m_frameTimer(new QTimer(this))
{
    setObjectName(QStringLiteral("voicePulse"));
    setFixedSize(270, 270);
    setAttribute(Qt::WA_TransparentForMouseEvents);
    setAttribute(Qt::WA_TranslucentBackground);
    m_frameTimer->setTimerType(Qt::CoarseTimer);
    m_frameTimer->setInterval(33);
    connect(m_frameTimer, &QTimer::timeout, this, qOverload<>(&VoicePulseWidget::update));
}

void VoicePulseWidget::setState(State state)
{
    if (m_state == state)
        return;
    m_state = state;
    if (state == State::Hidden)
    {
        m_frameTimer->stop();
        hide();
    }
    else
    {
        m_clock.restart();
        show();
        raise();
        m_frameTimer->start();
    }
    update();
}

VoicePulseWidget::State VoicePulseWidget::state() const
{
    return m_state;
}

void VoicePulseWidget::paintEvent(QPaintEvent*)
{
    if (m_state == State::Hidden)
        return;

    const auto seconds = static_cast<double>(m_clock.elapsed()) / 1000.0;
    const auto beatPhase = std::fmod(seconds * (m_state == State::Listening ? 1.25 : 0.92), 1.0);
    const auto beat = heartbeat(beatPhase);
    const auto center = QPointF(width() / 2.0, height() / 2.0 - 8.0);
    const QColor accent = m_state == State::Listening  ? EllaDesign::Color::Lavender
                          : m_state == State::Speaking ? EllaDesign::Color::Accent
                                                       : EllaDesign::Color::DeepViolet.lighter(175);

    QPainter painter(this);
    painter.setRenderHint(QPainter::Antialiasing);

    for (int ring = 3; ring >= 1; --ring)
    {
        const auto drift = std::fmod(seconds * 0.42 + ring * 0.21, 1.0);
        const auto radius = 57.0 + ring * 13.0 + drift * 16.0 + beat * 4.0;
        auto color = accent;
        color.setAlphaF(static_cast<float>((1.0 - drift) * (0.10 + ring * 0.025)));
        painter.setPen(QPen(color, 1.2));
        painter.setBrush(Qt::NoBrush);
        painter.drawEllipse(center, radius, radius);
    }

    QRadialGradient core(center, 58.0 + beat * 7.0);
    auto inner = accent;
    inner.setAlpha(115);
    auto outer = accent;
    outer.setAlpha(8);
    core.setColorAt(0.0, inner);
    core.setColorAt(0.48, QColor(18, 13, 29, 240));
    core.setColorAt(1.0, outer);
    painter.setPen(QPen(QColor(accent.red(), accent.green(), accent.blue(), 170), 1.4));
    painter.setBrush(core);
    painter.drawEllipse(center, 57.0 + beat * 6.0, 57.0 + beat * 6.0);

    QPainterPath waveform;
    const auto left = center.x() - 43.0;
    const auto y = center.y();
    waveform.moveTo(left, y);
    waveform.lineTo(left + 12.0, y);
    waveform.lineTo(left + 18.0, y - 7.0 * beat);
    waveform.lineTo(left + 24.0, y + 8.0 * beat);
    waveform.lineTo(left + 31.0, y - 31.0 * beat);
    waveform.lineTo(left + 39.0, y + 22.0 * beat);
    waveform.lineTo(left + 47.0, y - 10.0 * beat);
    waveform.lineTo(left + 56.0, y);
    waveform.lineTo(left + 86.0, y);
    painter.setPen(QPen(accent, 2.2, Qt::SolidLine, Qt::RoundCap, Qt::RoundJoin));
    painter.setBrush(Qt::NoBrush);
    painter.drawPath(waveform);

    painter.setPen(EllaDesign::Color::Text);
    auto font = painter.font();
    font.setPointSize(11);
    font.setWeight(QFont::DemiBold);
    painter.setFont(font);
    const auto status = m_state == State::Listening  ? QStringLiteral("Listening")
                        : m_state == State::Speaking ? QStringLiteral("Speaking")
                                                     : QStringLiteral("Thinking");
    painter.drawText(QRectF(0, center.y() + 78.0, width(), 30.0), Qt::AlignCenter, status);
}
