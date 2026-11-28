#pragma once

#include <QElapsedTimer>
#include <QWidget>

class QTimer;

class VoicePulseWidget final : public QWidget
{
    Q_OBJECT

  public:
    enum class State
    {
        Hidden,
        Listening,
        Processing,
        Speaking
    };

    explicit VoicePulseWidget(QWidget* parent = nullptr);
    void setState(State state);
    [[nodiscard]] State state() const;

  protected:
    void paintEvent(QPaintEvent* event) override;

  private:
    QTimer* m_frameTimer{};
    QElapsedTimer m_clock;
    State m_state{State::Hidden};
};
