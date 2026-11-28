#include "UiComponents.hpp"

#include "DesktopIntegration.hpp"
#include "DesignTokens.hpp"

#include <QFont>
#include <QFileInfo>
#include <QJsonObject>
#include <QPropertyAnimation>
#include <QScrollBar>
#include <QStyle>
#include <QTextBlockFormat>
#include <QTextCharFormat>
#include <QTextCursor>
#include <QUrl>
#include <QVBoxLayout>

StatusPill::StatusPill(const QString& text, QWidget* parent) : QLabel(text, parent)
{
    setObjectName(QStringLiteral("statusPill"));
    setAlignment(Qt::AlignCenter);
    setSizePolicy(QSizePolicy::Minimum, QSizePolicy::Fixed);
    setTone(QStringLiteral("neutral"));
}

void StatusPill::setTone(const QString& tone)
{
    setProperty("tone", tone);
    style()->unpolish(this);
    style()->polish(this);
}

AnimatedDrawer::AnimatedDrawer(int expandedWidth, QWidget* parent)
    : QFrame(parent), m_expandedWidth(expandedWidth),
      m_animation(new QPropertyAnimation(this, "maximumWidth", this))
{
    setObjectName(QStringLiteral("drawer"));
    setMinimumWidth(0);
    setMaximumWidth(0);
    setSizePolicy(QSizePolicy::Fixed, QSizePolicy::Expanding);
    m_animation->setDuration(EllaDesign::MotionNormalMs);
    m_animation->setEasingCurve(QEasingCurve::OutCubic);
}

void AnimatedDrawer::setContent(QWidget* content)
{
    auto* layout = new QVBoxLayout(this);
    layout->setContentsMargins(0, 0, 0, 0);
    layout->addWidget(content);
}

void AnimatedDrawer::setOpen(bool open, bool animated)
{
    if (m_open == open && maximumWidth() == (open ? m_expandedWidth : 0))
        return;
    m_open = open;
    m_animation->stop();
    if (!animated)
    {
        setMaximumWidth(open ? m_expandedWidth : 0);
        return;
    }
    m_animation->setStartValue(maximumWidth());
    m_animation->setEndValue(open ? m_expandedWidth : 0);
    m_animation->start();
}

bool AnimatedDrawer::isOpen() const
{
    return m_open;
}

ConversationView::ConversationView(QWidget* parent) : QTextBrowser(parent)
{
    setObjectName(QStringLiteral("conversationView"));
    // Conversation attachments are actions, never browser navigation targets. Without
    // this, QTextBrowser also tries to load a clicked MP4 as a document while MPV opens it.
    setOpenLinks(false);
    setOpenExternalLinks(false);
    setFrameShape(QFrame::NoFrame);
    connect(this, &QTextBrowser::anchorClicked, this,
            [](const QUrl& url)
            {
                if (url.isLocalFile())
                {
                    const QFileInfo target(url.toLocalFile());
                    if (target.isDir())
                        DesktopIntegration::openFolder(target.absoluteFilePath());
                    else
                        DesktopIntegration::playVideo(target.absoluteFilePath());
                }
            });
}

void ConversationView::appendSpeaker(const QString& speaker, const QColor& color)
{
    auto* scroll = verticalScrollBar();
    const auto follow = scroll->value() >= scroll->maximum() - 2;
    const auto oldPosition = scroll->value();
    QTextCursor cursor(document());
    cursor.movePosition(QTextCursor::End);
    if (!document()->isEmpty())
        cursor.insertBlock();
    m_userTurn = speaker.compare(QStringLiteral("You"), Qt::CaseInsensitive) == 0;

    QTextBlockFormat speakerBlock;
    speakerBlock.setTopMargin(16.0);
    speakerBlock.setBottomMargin(m_userTurn ? 11.0 : 4.0);
    speakerBlock.setLeftMargin(m_userTurn ? 18.0 : 4.0);
    speakerBlock.setRightMargin(m_userTurn ? 18.0 : 4.0);
    speakerBlock.setBackground(m_userTurn ? QColor(210, 195, 246, 16)
                                          : QColor(Qt::transparent));
    cursor.setBlockFormat(speakerBlock);
    QTextCharFormat format;
    format.setForeground(color);
    format.setFontWeight(QFont::DemiBold);
    format.setFontPointSize(9.5);
    format.setFontLetterSpacing(101.2);
    cursor.insertText(speaker.toUpper(), format);
    cursor.insertText(QString(QChar::LineSeparator));
    scroll->setValue(follow ? scroll->maximum() : oldPosition);
}

void ConversationView::appendStreamText(const QString& text)
{
    auto* scroll = verticalScrollBar();
    const auto follow = scroll->value() >= scroll->maximum() - 2;
    const auto oldPosition = scroll->value();
    QTextCursor cursor(document());
    cursor.movePosition(QTextCursor::End);
    QTextCharFormat format;
    format.setForeground(EllaDesign::Text);
    format.setFontPointSize(12.75);
    cursor.insertText(text, format);
    scroll->setValue(follow ? scroll->maximum() : oldPosition);
}

void ConversationView::appendRosyBatch(
    const QString& title, const QString& outputDirectory, const QJsonArray& clips)
{
    auto* scroll = verticalScrollBar();
    const auto follow = scroll->value() >= scroll->maximum() - 2;
    const auto oldPosition = scroll->value();
    QTextCursor cursor(document());
    cursor.movePosition(QTextCursor::End);
    if (!document()->isEmpty())
        cursor.insertBlock();
    QTextBlockFormat block;
    block.setTopMargin(18.0);
    block.setBottomMargin(12.0);
    block.setLeftMargin(4.0);
    block.setRightMargin(4.0);
    cursor.setBlockFormat(block);

    QString html = QStringLiteral(
        "<div style='background:#12101a;border:1px solid #42355f;border-radius:12px;"
        "padding:14px;'>"
        "<div style='color:#d2c3f6;font-size:15px;font-weight:700;'>%1</div>"
        "<div style='color:#81798d;font-size:10px;margin-bottom:10px;'>%2 clips saved locally</div>")
                       .arg(title.toHtmlEscaped())
                       .arg(clips.size());
    for (const auto& clipValue : clips)
    {
        const auto clip = clipValue.toObject();
        const auto path = clip.value(QStringLiteral("path")).toString();
        const auto thumbnailPath = clip.value(QStringLiteral("thumbnailPath")).toString();
        const auto fileUrl = QUrl::fromLocalFile(path).toString().toHtmlEscaped();
        const auto captionState = clip.value(QStringLiteral("captions")).toBool()
            ? QStringLiteral("CAPTIONED") : QStringLiteral("NO CAPTIONS");
        html += QStringLiteral(
            "<table cellspacing='0' cellpadding='8' width='100%' style='margin-top:8px;"
            "background:#181522;border:1px solid #362b4d;'><tr>");
        if (!thumbnailPath.isEmpty() && QFileInfo::exists(thumbnailPath))
        {
            html += QStringLiteral("<td width='72'><img src='%1' width='64' height='114'></td>")
                        .arg(QUrl::fromLocalFile(thumbnailPath).toString().toHtmlEscaped());
        }
        html += QStringLiteral(
            "<td><div style='color:#f7f3ff;font-size:13px;font-weight:700;'>Clip %1</div>"
            "<div style='color:#d2c3f6;font-size:10px;'>%2 sec · starts %3s · %4</div>"
            "<div style='color:#bdb4cc;font-size:10px;margin-top:5px;'>%5</div>"
            "<div style='margin-top:7px;'><a style='color:#b996ff;' href='%6'>▶ Play clip</a></div>"
            "</td></tr></table>")
                    .arg(clip.value(QStringLiteral("index")).toInt())
                    .arg(clip.value(QStringLiteral("durationSeconds")).toDouble(), 0, 'f', 0)
                    .arg(clip.value(QStringLiteral("startSeconds")).toDouble(), 0, 'f', 1)
                    .arg(captionState)
                    .arg(clip.value(QStringLiteral("selectionReason")).toString().toHtmlEscaped())
                    .arg(fileUrl);
    }
    if (!outputDirectory.isEmpty())
    {
        html += QStringLiteral(
            "<div style='margin-top:10px;'><a style='color:#b996ff;' href='%1'>Open clips folder →</a></div>")
                    .arg(QUrl::fromLocalFile(outputDirectory).toString().toHtmlEscaped());
    }
    html += QStringLiteral("</div>");
    cursor.insertHtml(html);
    cursor.insertBlock();
    scroll->setValue(follow ? scroll->maximum() : oldPosition);
}
