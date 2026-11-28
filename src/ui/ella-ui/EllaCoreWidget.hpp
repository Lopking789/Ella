#pragma once

#include "PresentationState.hpp"

#include <QElapsedTimer>
#include <QWidget>

class QTimer;

class EllaCoreWidget final : public QWidget
{
    Q_OBJECT

  public:
    explicit EllaCoreWidget(QWidget* parent = nullptr);
    void setPresentationState(PresentationState state);
    void setCompact(bool compact);
    void setDisplayExtent(int extent);
    [[nodiscard]] PresentationState presentationState() const;

  protected:
    void paintEvent(QPaintEvent* event) override;
    void showEvent(QShowEvent* event) override;
    void hideEvent(QHideEvent* event) override;
    void changeEvent(QEvent* event) override;

  private:
    void updateAnimationPolicy();
    QTimer* m_frameTimer{};
    QElapsedTimer m_clock;
    QElapsedTimer m_stateClock;
    PresentationState m_state{PresentationState::Idle};
    bool m_compact{};
    int m_idleExtent{520};
};
