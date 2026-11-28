#include "EllaTheme.hpp"

#include "DesignTokens.hpp"

#include <QColor>

namespace
{
QString rgba(const QColor& color, int alpha)
{
    return QStringLiteral("rgba(%1,%2,%3,%4)")
        .arg(color.red()).arg(color.green()).arg(color.blue()).arg(alpha);
}
} // namespace

QString EllaTheme::applicationStyleSheet()
{
    using namespace EllaDesign;
    QString qss = QStringLiteral(R"QSS(
        * { font-family: "Inter", "Noto Sans", sans-serif; color: @TEXT@; font-size: 13px; }
        QMainWindow, #appRoot, #body {
            background: qradialgradient(cx:0.5, cy:0.38, radius:0.68, fx:0.5, fy:0.38,
                stop:0 @AMBIENT@, stop:0.42 @BG@, stop:1 @BG@);
        }
        QWidget { background: transparent; }
        QDialog { background: @ELEVATED@; }
        QLabel { border: none; }

        QWidget[material="subtle"], QFrame[material="subtle"] {
            background: @GLASS_SUBTLE@; border: 1px solid @BORDER_SOFT@; border-radius: 14px;
        }
        QWidget[material="standard"], QFrame[material="standard"] {
            background: qlineargradient(x1:0, y1:0, x2:1, y2:1,
                stop:0 @GLASS_STANDARD@, stop:1 @GLASS_DEEP@);
            border: 1px solid @BORDER@; border-radius: 18px;
        }
        QWidget[material="strong"], QFrame[material="strong"] {
            background: qlineargradient(x1:0, y1:0, x2:1, y2:1,
                stop:0 @GLASS_HOVER@, stop:1 @GLASS_STRONG@);
            border: 1px solid @BORDER@; border-radius: 18px;
        }

        #topBar { background: @TOPBAR@; border-bottom: 1px solid @BORDER_SOFT@; }
        #brand { font-size: 17px; font-weight: 750; letter-spacing: 4px; color: @TEXT@; }
        #brandMark { color: @LAVENDER@; font-size: 8px; }
        #drawerToggle, #settingsButton, #rosyDockButton, #rosyBackgroundButton {
            background: transparent; border: 1px solid transparent; border-radius: 9px;
            min-width: 34px; min-height: 34px; color: @TEXT_MUTED@; font-size: 17px;
        }
        #drawerToggle:hover, #settingsButton:hover, #rosyDockButton:hover, #rosyBackgroundButton:hover {
            background: @GLASS_HOVER@; border-color: @BORDER@; color: @TEXT@;
        }
        #rosyDockButton {
            background: @ACCENT_GLASS@; border-color: @ACCENT_BORDER@;
        }
        #rosyBackgroundButton { min-width: 30px; min-height: 30px; }
        #statusPill, #connectionState, #taskState {
            background: @GLASS_SUBTLE@; border: 1px solid @BORDER_SOFT@;
            border-radius: 9px; padding: 4px 9px; color: @TEXT_SECONDARY@;
            font-size: 10px; font-weight: 650;
        }
        #connectionState[tone="success"], #taskState[tone="success"] { color: @SUCCESS@; }
        #connectionState[tone="warning"], #taskState[tone="warning"] { color: @WARNING@; }
        #connectionState[tone="error"], #taskState[tone="error"] {
            color: @ERROR@; background: @ERROR_GLASS@; border-color: @ERROR_BORDER@;
        }
        #brainMode, #profileSelector {
            background: @GLASS_STANDARD@; border: 1px solid @BORDER@;
            border-radius: 9px; padding: 6px 27px 6px 11px; font-size: 11px; font-weight: 650;
        }
        QComboBox::drop-down { border: none; width: 24px; }
        QComboBox QAbstractItemView {
            background: @ELEVATED@; border: 1px solid @BORDER_HOVER@;
            selection-background-color: @GLASS_ACTIVE@; padding: 6px; outline: none;
        }

        #drawer { background: @DRAWER@; border: 1px solid @BORDER@; border-radius: 18px; }
        #drawerContent { background: transparent; }
        #mainStage { background: @STAGE@; border: 1px solid @BORDER_SOFT@; border-radius: 20px; }
        #eyebrow, #drawerSection {
            color: @TEXT_MUTED@; font-size: 10px; font-weight: 750; letter-spacing: 1.6px;
        }
        #drawerSection { margin-top: 5px; }
        #mutedText, #activityDetail, #settingsNote { color: @TEXT_MUTED@; font-size: 12px; }
        #friendlyActivity { color: @TEXT_SECONDARY@; font-size: 15px; padding: 12px 0; }

        #conversationSearch { padding: 8px 10px; }
        #sidebarUtility, #conversationHistoryItem, #rosyLauncher {
            background: transparent; border: 1px solid transparent; text-align: left;
            color: @TEXT_SECONDARY@;
        }
        #sidebarUtility:hover, #conversationHistoryItem:hover, #rosyLauncher:hover {
            background: @GLASS_HOVER@; border-color: @BORDER_SOFT@; color: @TEXT@;
        }
        #newConversation {
            background: @GLASS_ACTIVE@; border: 1px solid @BORDER_HOVER@;
            color: @LAVENDER@; text-align: left; font-weight: 650;
        }
        #newConversation:hover { background: @ACCENT_GLASS@; border-color: @ACCENT_BORDER@; }
        #workspaceList, #conversationList { border: none; background: transparent; padding: 2px; }
        #workspaceList::item, #conversationList::item {
            padding: 8px 8px; margin: 1px 0; color: @TEXT_SECONDARY@; border-radius: 8px;
        }
        #workspaceList::item:hover, #conversationList::item:hover { background: @GLASS_HOVER@; color: @TEXT@; }
        #workspaceList::item:selected, #conversationList::item:selected {
            background: @GLASS_ACTIVE@; color: @TEXT@; border-left: 2px solid @ACCENT@;
        }

        #greeting { color: @TEXT@; font-size: 27px; font-weight: 540; margin-top: 4px; }
        #stateCaption { color: @LAVENDER@; font-size: 12px; margin-top: 5px; }
        #heroPrivacy { color: @TEXT_MUTED@; font-size: 11px; margin: 4px 0 8px 0; }
        #heroPrivacy[tone="success"] { color: @SUCCESS@; }
        #heroPrivacy[tone="warning"] { color: @WARNING@; }
        #privacyIndicator {
            background: @GLASS_SUBTLE@; border: 1px solid @BORDER_SOFT@;
            border-radius: 9px; color: @TEXT_SECONDARY@; padding: 4px 9px; font-size: 10px;
        }
        #conversationView {
            background: transparent; border: none; padding: 18px 10%;
            selection-background-color: @ACCENT_GLASS@;
        }
        #composer {
            background: qlineargradient(x1:0, y1:0, x2:1, y2:1,
                stop:0 @COMPOSER_A@, stop:1 @COMPOSER_B@);
            border: 1px solid @BORDER_HOVER@; border-radius: 16px;
        }
        #composer[focused="true"] { border-color: @ACCENT_BORDER@; }
        #messageInput {
            background: transparent; border: none; padding: 7px 8px; font-size: 14px;
            selection-background-color: @ACCENT_GLASS@;
        }
        #messageInput:focus { border: none; }
        #composerUtility, #micButton {
            background: transparent; border: 1px solid transparent; border-radius: 20px;
            color: @TEXT_MUTED@; font-size: 16px;
        }
        #composerUtility:hover, #micButton:hover {
            background: @GLASS_HOVER@; border-color: @BORDER_SOFT@; color: @LAVENDER@;
        }
        #micButton[active="true"] {
            background: @ACCENT_GLASS@; border-color: @ACCENT_BORDER@; color: @LAVENDER@;
        }
        #composerUtility:disabled { color: @DISABLED@; }
        #sendButton {
            background: qlineargradient(x1:0, y1:0, x2:1, y2:1,
                stop:0 @LAVENDER@, stop:1 @ACCENT@);
            color: @BG@; border: none; border-radius: 11px; font-size: 19px; font-weight: 800;
        }
        #sendButton:hover { border: 1px solid @LAVENDER@; }
        #sendButton:disabled { background: @GLASS_STANDARD@; color: @TEXT_MUTED@; }
        #stopButton {
            background: @ERROR_GLASS@; color: @ERROR@;
            border: 1px solid @ERROR_BORDER@; border-radius: 10px;
        }
        #composerHint { color: @TEXT_MUTED@; font-size: 10px; }

        QPushButton, QToolButton {
            background: @GLASS_STANDARD@; border: 1px solid @BORDER@;
            border-radius: 10px; padding: 8px 11px; color: @TEXT_SECONDARY@;
        }
        QPushButton:hover, QToolButton:hover {
            background: @GLASS_HOVER@; border-color: @BORDER_HOVER@; color: @TEXT@;
        }
        QPushButton:focus, QToolButton:focus, QComboBox:focus, QListWidget:focus,
        QPlainTextEdit:focus, QLineEdit:focus, QSpinBox:focus { border: 1px solid @ACCENT_BORDER@; }
        QPushButton:disabled { color: @DISABLED@; background: @GLASS_SUBTLE@; border-color: @BORDER_SOFT@; }
        #compactAction { padding: 5px; font-size: 10px; min-width: 24px; }

        QListWidget, QPlainTextEdit, QLineEdit, QSpinBox, QTextBrowser {
            background: @FIELD@; border: 1px solid @BORDER@; border-radius: 10px;
            padding: 8px; selection-background-color: @ACCENT_GLASS@;
        }
        QListWidget::item { padding: 6px; color: @TEXT_SECONDARY@; }
        QListWidget::item:selected { background: @GLASS_ACTIVE@; color: @TEXT@; border-radius: 7px; }
        #projectFiles, #memoryStatus { border: none; background: @GLASS_SUBTLE@; }
        QMenu { background: @ELEVATED@; border: 1px solid @BORDER_HOVER@; border-radius: 10px; padding: 6px; }
        QMenu::item { padding: 8px 28px 8px 12px; border-radius: 7px; color: @TEXT_SECONDARY@; }
        QMenu::item:selected { background: @GLASS_ACTIVE@; color: @TEXT@; }
        QMenu::separator { height: 1px; background: @BORDER_SOFT@; margin: 5px 8px; }

        #rosyTitle { color: @LAVENDER@; font-size: 27px; font-weight: 800; letter-spacing: 5px; }
        #rosyNote { color: @TEXT_SECONDARY@; background: @GLASS_SUBTLE@; border: 1px solid @BORDER@;
            border-radius: 10px; padding: 10px; }
        #rosyGenerate { background: @ACCENT@; color: @BG@; border: none; font-size: 14px; font-weight: 750; padding: 11px; }
        #rosyGenerate:hover { background: @LAVENDER@; }
        #rosyGenerate:disabled { background: @GLASS_STANDARD@; color: @TEXT_MUTED@; }
        #rosyStatus { color: @TEXT_SECONDARY@; }
        #rosyPreviewCard { background: @GLASS_STANDARD@; border: 1px solid @BORDER@; border-radius: 14px; }
        #rosyThumbnail { background: @BG@; border: 1px solid @BORDER@; border-radius: 9px; color: @TEXT_MUTED@; }
        #rosyEditedPreview { background: @BG@; border: 1px solid @BORDER_HOVER@; border-radius: 14px;
            color: @TEXT_MUTED@; padding: 2px; }
        #rosyPreviewTitle { color: @TEXT@; font-size: 16px; font-weight: 700; }
        #rosyResults { background: transparent; border: none; padding: 1px; outline: none; }
        #rosyResults::item { padding: 0; margin: 0; background: transparent; border: none; }
        #rosyResults::item:selected { background: transparent; border: none; }
        #rosyClipCard {
            background: @GLASS_STANDARD@; border: 1px solid @BORDER@; border-radius: 14px;
        }
        #rosyClipCard:hover { background: @GLASS_HOVER@; border-color: @BORDER_HOVER@; }
        #rosyClipThumbnail { background: @BG@; border: 1px solid @BORDER@; border-radius: 9px;
            color: @TEXT_MUTED@; font-size: 9px; font-weight: 700; }
        #rosyClipTitle { color: @TEXT@; font-size: 16px; font-weight: 750; }
        #rosyClipMeta { color: @LAVENDER@; font-size: 10px; font-weight: 650; }
        #rosyClipReason { color: @TEXT_SECONDARY@; font-size: 11px; }
        #rosyPlayClip { background: @ACCENT_GLASS@; border-color: @ACCENT_BORDER@;
            color: @LAVENDER@; font-weight: 700; padding: 6px 10px; }
        #rosyPlayClip:hover { background: @GLASS_ACTIVE@; color: @TEXT@; }
        #rosyResultAction { background: @GLASS_SUBTLE@; padding: 6px 9px; font-size: 10px; }
        QProgressBar { background: @FIELD@; border: 1px solid @BORDER@; border-radius: 7px; text-align: center; }
        QProgressBar::chunk { background: @ACCENT@; border-radius: 6px; }

        QScrollArea { border: none; }
        QScrollBar:vertical { background: transparent; width: 7px; margin: 1px; }
        QScrollBar::handle:vertical { background: @SCROLL@; border-radius: 3px; min-height: 30px; }
        QScrollBar::handle:vertical:hover { background: @SCROLL_HOVER@; }
        QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical { height: 0; }
        QScrollBar::add-page:vertical, QScrollBar::sub-page:vertical { background: transparent; }
        QToolTip { background: @ELEVATED@; color: @TEXT@; border: 1px solid @BORDER_HOVER@; padding: 6px; }
        #libraryTitle { font-size: 24px; font-weight: 650; color: @TEXT@; }
        #libraryButton, #openModelLibrary { color: @LAVENDER@; border-color: @BORDER@; }
        #localModelList::item { padding: 12px; }
    )QSS");

    const auto replace = [&qss](const QString& key, const QString& value) { qss.replace(key, value); };
    replace(QStringLiteral("@BG@"), Color::Background.name());
    replace(QStringLiteral("@ELEVATED@"), Color::Elevated.name());
    replace(QStringLiteral("@LAVENDER@"), Color::Lavender.name());
    replace(QStringLiteral("@ACCENT@"), Color::Accent.name());
    replace(QStringLiteral("@TEXT@"), Color::Text.name());
    replace(QStringLiteral("@TEXT_SECONDARY@"), Color::TextSecondary.name());
    replace(QStringLiteral("@TEXT_MUTED@"), Color::TextMuted.name());
    replace(QStringLiteral("@SUCCESS@"), Color::Success.name());
    replace(QStringLiteral("@WARNING@"), Color::Warning.name());
    replace(QStringLiteral("@ERROR@"), Color::Error.name());
    replace(QStringLiteral("@AMBIENT@"), rgba(Color::Accent, 22));
    replace(QStringLiteral("@TOPBAR@"), rgba(Color::Elevated, 238));
    replace(QStringLiteral("@DRAWER@"), rgba(Color::Lavender, Glass::SubtleAlpha + 4));
    replace(QStringLiteral("@STAGE@"), rgba(Color::Elevated, 218));
    replace(QStringLiteral("@GLASS_SUBTLE@"), rgba(Color::Lavender, Glass::SubtleAlpha));
    replace(QStringLiteral("@GLASS_STANDARD@"), rgba(Color::Lavender, Glass::StandardAlpha));
    replace(QStringLiteral("@GLASS_HOVER@"), rgba(Color::Lavender, Glass::HoverAlpha));
    replace(QStringLiteral("@GLASS_ACTIVE@"), rgba(Color::Accent, Glass::ActiveAlpha));
    replace(QStringLiteral("@GLASS_DEEP@"), rgba(Color::DeepViolet, 44));
    replace(QStringLiteral("@GLASS_STRONG@"), rgba(Color::DeepViolet, Glass::StrongVioletAlpha));
    replace(QStringLiteral("@BORDER_SOFT@"), rgba(Color::Lavender, 28));
    replace(QStringLiteral("@BORDER@"), rgba(Color::Lavender, Glass::BorderAlpha));
    replace(QStringLiteral("@BORDER_HOVER@"), rgba(Color::Lavender, Glass::BorderHoverAlpha));
    replace(QStringLiteral("@ACCENT_GLASS@"), rgba(Color::Accent, 52));
    replace(QStringLiteral("@ACCENT_BORDER@"), rgba(Color::Accent, 112));
    replace(QStringLiteral("@ERROR_GLASS@"), rgba(Color::Error, 28));
    replace(QStringLiteral("@ERROR_BORDER@"), rgba(Color::Error, 82));
    replace(QStringLiteral("@COMPOSER_A@"), rgba(Color::Lavender, 24));
    replace(QStringLiteral("@COMPOSER_B@"), rgba(Color::DeepViolet, 54));
    replace(QStringLiteral("@FIELD@"), rgba(Color::Elevated, 224));
    replace(QStringLiteral("@DISABLED@"), rgba(Color::TextMuted, 145));
    replace(QStringLiteral("@SCROLL@"), rgba(Color::Lavender, 50));
    replace(QStringLiteral("@SCROLL_HOVER@"), rgba(Color::Lavender, 89));
    return qss;
}
