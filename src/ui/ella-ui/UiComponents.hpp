#pragma once

#include <QFrame>
#include <QJsonArray>
#include <QLabel>
#include <QTextBrowser>

class QPropertyAnimation;

class StatusPill final : public QLabel
{
  public:
    explicit StatusPill(const QString& text = {}, QWidget* parent = nullptr);
    void setTone(const QString& tone);
};

class AnimatedDrawer final : public QFrame
{
    Q_OBJECT

  public:
    explicit AnimatedDrawer(int expandedWidth, QWidget* parent = nullptr);
    void setContent(QWidget* content);
    void setOpen(bool open, bool animated = true);
    [[nodiscard]] bool isOpen() const;

  private:
    int m_expandedWidth{};
    bool m_open{};
    QPropertyAnimation* m_animation{};
};

class ConversationView final : public QTextBrowser
{
  public:
    explicit ConversationView(QWidget* parent = nullptr);
    void appendSpeaker(const QString& speaker, const QColor& color);
    void appendStreamText(const QString& text);
    void appendRosyBatch(
        const QString& title, const QString& outputDirectory, const QJsonArray& clips);

  private:
    bool m_userTurn{};
};
