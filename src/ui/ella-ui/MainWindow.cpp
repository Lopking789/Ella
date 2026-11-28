#include "MainWindow.hpp"

#include "DesktopIntegration.hpp"
#include "BrainConnection.hpp"
#include "DesignTokens.hpp"
#include "EllaCoreWidget.hpp"
#include "EllaTheme.hpp"
#include "GlobalShortcutPortal.hpp"
#include "ModelLibrary.hpp"
#include "UiComponents.hpp"

#include <QAction>
#include <QAbstractItemView>
#include <QApplication>
#include <QCheckBox>
#include <QColor>
#include <QComboBox>
#include <QDateTime>
#include <QDebug>
#include <QDialog>
#include <QDialogButtonBox>
#include <QDir>
#include <QEvent>
#include <QFile>
#include <QFileDialog>
#include <QFileInfo>
#include <QFont>
#include <QFormLayout>
#include <QFrame>
#include <QFutureWatcher>
#include <QGridLayout>
#include <QGroupBox>
#include <QHBoxLayout>
#include <QHeaderView>
#include <QInputDialog>
#include <QIcon>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <QKeySequence>
#include <QLabel>
#include <QLineEdit>
#include <QListWidget>
#include <QMenu>
#include <QMessageBox>
#include <QMovie>
#include <QNetworkAccessManager>
#include <QNetworkReply>
#include <QNetworkRequest>
#include <QPainter>
#include <QPixmap>
#include <QPlainTextEdit>
#include <QPointer>
#include <QProgressBar>
#include <QPushButton>
#include <QScrollArea>
#include <QSettings>
#include <QShortcut>
#include <QSignalBlocker>
#include <QTextDocument>
#include <QSpinBox>
#include <QSplitter>
#include <QStyle>
#include <QSystemTrayIcon>
#include <QTextBrowser>
#include <QTextCharFormat>
#include <QTextCursor>
#include <QTimer>
#include <QToolButton>
#include <QUrl>
#include <QUuid>
#include <QVBoxLayout>
#include <QResizeEvent>
#include <QtConcurrentRun>

#include <utility>

#include <unistd.h>

namespace
{
const auto AdultRoleplayMode = QStringLiteral("LOCAL — ADULT ROLEPLAY");

bool isLocalMode(const QString& mode)
{
    return mode == QStringLiteral("LOCAL") || mode == AdultRoleplayMode;
}

bool isEnabledValue(const QString& value)
{
    const auto normalized = value.trimmed().toLower();
    return normalized == QStringLiteral("true") || normalized == QStringLiteral("1") ||
           normalized == QStringLiteral("yes") || normalized == QStringLiteral("on");
}

void traceUi(const QString& boundary, const QString& message)
{
    if (isEnabledValue(qEnvironmentVariable("ELLA_DIAGNOSTICS")))
    {
        const auto line = QStringLiteral("[%1] [ELLA-DIAG] [%2] %3")
                              .arg(QDateTime::currentDateTimeUtc().toString(Qt::ISODateWithMs),
                                   boundary, message);
        qInfo().noquote() << line;
        const auto path = qEnvironmentVariable("ELLA_DIAGNOSTIC_LOG");
        if (!path.isEmpty())
        {
            QFile file(path);
            if (file.open(QIODevice::WriteOnly | QIODevice::Append | QIODevice::Text))
            {
                file.write(line.toUtf8());
                file.write("\n");
            }
        }
    }
}

QIcon rosyIcon()
{
    QPixmap pixmap(32, 32);
    pixmap.fill(Qt::transparent);
    QPainter painter(&pixmap);
    painter.setRenderHint(QPainter::Antialiasing);
    painter.translate(16, 16);
    painter.setPen(Qt::NoPen);
    painter.setBrush(QColor(QStringLiteral("#9F70FF")));
    for (int angle = 0; angle < 360; angle += 60)
    {
        painter.save();
        painter.rotate(angle);
        painter.drawEllipse(QRectF(-4.2, -13.0, 8.4, 13.0));
        painter.restore();
    }
    painter.setBrush(QColor(QStringLiteral("#D2C3F6")));
    painter.drawEllipse(QRectF(-5.2, -5.2, 10.4, 10.4));
    painter.setBrush(QColor(QStringLiteral("#36255C")));
    painter.drawEllipse(QRectF(-2.2, -2.2, 4.4, 4.4));
    return QIcon(pixmap);
}

qint64 processCpuTicks()
{
    QFile file(QStringLiteral("/proc/self/stat"));
    if (!file.open(QIODevice::ReadOnly))
        return 0;
    const auto line = file.readAll();
    const auto close = line.lastIndexOf(')');
    const auto fields = line.mid(close + 2).split(' ');
    if (fields.size() <= 12)
        return 0;
    return fields[11].toLongLong() + fields[12].toLongLong();
}

QString processMemoryUsage()
{
    QFile file(QStringLiteral("/proc/self/status"));
    if (!file.open(QIODevice::ReadOnly))
        return QStringLiteral("unavailable");
    const auto lines = file.readAll().split('\n');
    for (const auto& line : lines)
    {
        if (line.startsWith("VmRSS:"))
            return QString::fromUtf8(line.mid(6).trimmed());
    }
    return QStringLiteral("unavailable");
}

QString gpuUsage()
{
    const QDir drm(QStringLiteral("/sys/class/drm"));
    for (const auto& card : drm.entryList({QStringLiteral("card[0-9]*")}, QDir::Dirs))
    {
        QFile busy(drm.filePath(card + QStringLiteral("/device/gpu_busy_percent")));
        if (busy.open(QIODevice::ReadOnly))
            return QStringLiteral("%1%").arg(QString::fromUtf8(busy.readAll()).trimmed());
    }
    return QStringLiteral("driver metric unavailable");
}

QString naturalnessSummary(const QJsonObject& metrics)
{
    if (metrics.isEmpty())
        return QStringLiteral("No response has been analyzed in this session yet.");
    QStringList blocked;
    for (const auto& value : metrics.value(QStringLiteral("blockedPhrases")).toArray())
        blocked.append(value.toString());
    return QStringLiteral(
               "Length target: %1\nTone: %2\nRepetition score: %3\nNarration: %4%\n"
               "Follow-up question needed: %5\nBlocked recent wording: %6")
        .arg(metrics.value(QStringLiteral("responseLengthTarget")).toString(),
             metrics.value(QStringLiteral("detectedTone")).toString())
        .arg(metrics.value(QStringLiteral("repetitionScore")).toDouble(), 0, 'f', 3)
        .arg(metrics.value(QStringLiteral("narrationPercentage")).toDouble(), 0, 'f', 1)
        .arg(metrics.value(QStringLiteral("followUpQuestionNecessary")).toBool()
                 ? QStringLiteral("yes") : QStringLiteral("no"),
             blocked.isEmpty() ? QStringLiteral("none") : blocked.join(QStringLiteral(" · ")));
}
} // namespace

MainWindow::MainWindow(const QString& brainProgram, bool enableTray, QWidget* parent)
    : QMainWindow(parent), m_brain(new BrainConnection(brainProgram, this)),
      m_conversationId(QUuid::createUuid().toString(QUuid::WithoutBraces))
{
    QSettings settings;
    const auto applySetting = [&settings](const char* environmentName, const char* settingName)
    {
        if (qEnvironmentVariableIsEmpty(environmentName))
        {
            const auto value = settings.value(QString::fromUtf8(settingName)).toString();
            if (!value.isEmpty())
            {
                qputenv(environmentName, value.toUtf8());
            }
        }
    };
    applySetting("ELLA_LOCAL_MODEL", "local/modelPath");
    applySetting("ELLA_LLAMA_SERVER", "local/serverPath");
    applySetting("ELLA_LLAMA_ENDPOINT", "local/endpoint");
    applySetting("ELLA_LOCAL_REASONING", "local/reasoning");
    applySetting("ELLA_LOCAL_GPU", "local/useGpu");
    applySetting("ELLA_MAX_REVISION_CYCLES", "review/maxCycles");
    applySetting("ELLA_WHISPER_CLI", "voice/whisperCli");
    applySetting("ELLA_WHISPER_MODEL", "voice/whisperModel");
    applySetting("ELLA_WHISPER_VAD_MODEL", "voice/vadModel");
    applySetting("ELLA_TTS_ENABLED", "voice/ttsEnabled");
    applySetting("ELLA_CHATTERBOX_RUNNER", "voice/chatterboxRunner");
    applySetting("ELLA_KOKORO_RUNNER", "voice/kokoroRunner");
    applySetting("ELLA_TTS_VOICE", "voice/voicePath");
    applySetting("ELLA_TTS_VOICE_AUTHORIZED", "voice/voiceAuthorized");
    m_continuousVoice = settings.value(QStringLiteral("voice/continuous"), false).toBool();
    m_adultRoleplayEnabled =
        settings.value(QStringLiteral("privacy/adultRoleplayEnabled"), false).toBool() ||
        isEnabledValue(qEnvironmentVariable("ELLA_SMOKE_ADULT_ENABLED"));
    auto startupMode = qEnvironmentVariable("ELLA_SMOKE_MODE");
    if (startupMode.isEmpty())
    {
        startupMode =
            settings.value(QStringLiteral("brain/selectedMode"), QStringLiteral("SOL")).toString();
    }
    if (startupMode == AdultRoleplayMode && !m_adultRoleplayEnabled)
    {
        startupMode = QStringLiteral("LOCAL");
    }

    m_network = new QNetworkAccessManager(this);
    buildInterface();
    if (findBrainMode(startupMode) >= 0)
    {
        m_modeCombo->setCurrentIndex(findBrainMode(startupMode));
    }
    applyTheme();
    configureTray(enableTray);

    m_globalShortcut = new GlobalShortcutPortal(this);
    connect(m_globalShortcut, &GlobalShortcutPortal::activated, this,
            [this]
            {
                if (isVisible() && isActiveWindow())
                {
                    hide();
                }
                else
                {
                    showNormal();
                    raise();
                    activateWindow();
                    m_input->setFocus();
                }
            });
    connect(m_globalShortcut, &GlobalShortcutPortal::statusChanged, this,
            [this](const QString& status)
            {
                m_toolActivity->setText(status);
                appendDiagnostic(status);
            });
    if (enableTray && settings.value(QStringLiteral("system/globalShortcut"), false).toBool())
    {
        QTimer::singleShot(0, m_globalShortcut, &GlobalShortcutPortal::requestActivationShortcut);
    }

    connect(m_brain, &BrainConnection::connectedChanged, this,
            [this](bool connected)
            {
                m_connectionLabel->setText(connected ? QStringLiteral("Connected")
                                                     : QStringLiteral("Connecting"));
                m_connectionLabel->setTone(connected ? QStringLiteral("success")
                                                     : QStringLiteral("warning"));
                m_sendButton->setEnabled(connected);
                if (!connected)
                    setPresentationState(PresentationState::Offline,
                                         QStringLiteral("Reconnecting to Ella’s brain…"));
            });
    connect(m_brain, &BrainConnection::protocolEvent, this, &MainWindow::handleProtocolEvent);
    connect(m_brain, &BrainConnection::diagnostic, this,
            [this](const QString& message)
            {
                appendDiagnostic(message);
                m_toolActivity->setText(QStringLiteral(
                    "Ella encountered a backend issue. Open the developer panel for details."));
                if (m_smokeMode && message.contains("error", Qt::CaseInsensitive))
                {
                    m_smokeFinished = true;
                    QApplication::exit(1);
                }
            });

    m_brain->start();
    configurePreviewCapture();
}

MainWindow::~MainWindow()
{
    shutdownBrain();
}

void MainWindow::startSmokeTest()
{
    m_smokeMode = true;
    const auto requestedSize = qEnvironmentVariable("ELLA_SMOKE_SIZE").split(QLatin1Char('x'));
    if (requestedSize.size() == 2)
    {
        bool widthOk = false;
        bool heightOk = false;
        const auto requestedWidth = requestedSize[0].toInt(&widthOk);
        const auto requestedHeight = requestedSize[1].toInt(&heightOk);
        if (widthOk && heightOk && requestedWidth >= minimumWidth() &&
            requestedHeight >= minimumHeight())
            resize(requestedWidth, requestedHeight);
    }
    show();
    const auto screenshotPath = qEnvironmentVariable("ELLA_SMOKE_SCREENSHOT");
    if (!screenshotPath.isEmpty() && qEnvironmentVariableIsEmpty("ELLA_UI_PREVIEW_STATE"))
    {
        QTimer::singleShot(700, this, [this, screenshotPath] { grab().save(screenshotPath); });
    }
    auto* timeout = new QTimer(this);
    timeout->setSingleShot(true);
    const auto requestedTimeout = qEnvironmentVariableIntValue("ELLA_SMOKE_TIMEOUT_MS");
    timeout->setInterval(requestedTimeout > 0 ? qBound(1000, requestedTimeout, 300000) : 45000);
    connect(timeout, &QTimer::timeout, this, [] { QApplication::exit(1); });
    timeout->start();
}

bool MainWindow::smokeSucceeded() const
{
    return m_smokeStreamStarted && m_smokeReceivedDelta && m_smokeFinished;
}

bool MainWindow::shutdownBrain()
{
    return m_brain->shutdownBlocking();
}

#if 0
void MainWindow::buildInterface()
{
    setWindowTitle(QStringLiteral("Ella — Native AI Assistant"));
    setMinimumSize(1080, 700);
    resize(1420, 880);

    auto* root = new QWidget(this);
    root->setObjectName("appRoot");
    auto* rootLayout = new QVBoxLayout(root);
    rootLayout->setContentsMargins(18, 14, 18, 18);
    rootLayout->setSpacing(12);

    auto* topBar = new QHBoxLayout;
    auto* brand = new QLabel(QStringLiteral("Ella"));
    brand->setObjectName("brand");
    auto* subtitle = new QLabel(QStringLiteral("Desktop assistant"));
    subtitle->setObjectName("subtitle");
    m_connectionLabel = new QLabel(QStringLiteral("Connecting"));
    m_connectionLabel->setObjectName("connectionState");
    auto* settings = new QToolButton;
    settings->setText(QStringLiteral("Settings"));
    settings->setObjectName("settingsButton");
    connect(settings, &QToolButton::clicked, this, &MainWindow::showSettings);
    topBar->addWidget(brand);
    topBar->addSpacing(12);
    topBar->addWidget(subtitle);
    topBar->addStretch();
    auto* newChat = new QPushButton(QStringLiteral("+  New conversation"));
    newChat->setObjectName(QStringLiteral("newConversation"));
    connect(newChat, &QPushButton::clicked, this,
            [this]
            {
                if (!m_activeMessageId.isEmpty() || m_voiceCapturing)
                    return;
                m_conversationId = QUuid::createUuid().toString(QUuid::WithoutBraces);
                m_conversation->clear();
                m_localOnlyCheck->setEnabled(true);
                m_localOnlyCheck->setChecked(isLocalMode(m_modeCombo->currentText()));
                m_modeCombo->setEnabled(true);
                m_input->setFocus();
            });
    topBar->addWidget(newChat);
    topBar->addSpacing(10);
    topBar->addWidget(m_connectionLabel);
    topBar->addSpacing(10);
    topBar->addWidget(settings);
    rootLayout->addLayout(topBar);

    auto* splitter = new QSplitter(Qt::Horizontal);
    splitter->setHandleWidth(12);
    splitter->addWidget(buildStatusPanel());
    splitter->addWidget(buildConversationPanel());
    splitter->addWidget(buildActivityPanel());
    splitter->setStretchFactor(0, 0);
    splitter->setStretchFactor(1, 1);
    splitter->setStretchFactor(2, 0);
    splitter->setSizes({290, 830, 240});
    splitter->setChildrenCollapsible(false);
    rootLayout->addWidget(splitter, 1);

    setCentralWidget(root);
}

QWidget* MainWindow::buildStatusPanel()
{
    auto* panel = new QWidget;
    panel->setObjectName("sidePanel");
    auto* layout = new QVBoxLayout(panel);
    layout->setContentsMargins(14, 16, 14, 16);

    auto* section = new QLabel(QStringLiteral("Brain"));
    section->setObjectName("sectionLabel");
    m_activeBrainLabel = new QLabel(QStringLiteral("SOL"));
    m_activeBrainLabel->setObjectName("activeBrain");
    m_activeBrainLabel->setAlignment(Qt::AlignCenter);
    m_modeCombo = new QComboBox;
    m_modeCombo->setObjectName(QStringLiteral("brainMode"));
    m_modeCombo->addItems(
        {QStringLiteral("SOL"), QStringLiteral("SOL + ASTRA"), QStringLiteral("LOCAL")});
    if (m_adultRoleplayEnabled)
    {
        m_modeCombo->addItem(AdultRoleplayMode);
    }
    connect(m_modeCombo, &QComboBox::currentIndexChanged, this,
            [this]
            {
                if (m_localOnlyCheck != nullptr && m_localOnlyCheck->isChecked() &&
                    !m_localOnlyCheck->isEnabled() && !isLocalMode(m_modeCombo->currentText()))
                {
                    m_modeCombo->setCurrentText(QStringLiteral("LOCAL"));
                    return;
                }
                if (m_modeCombo->currentText() == AdultRoleplayMode)
                {
                    m_localOnlyCheck->setChecked(true);
                }
                if (qEnvironmentVariableIsEmpty("ELLA_SMOKE_MODE"))
                {
                    QSettings().setValue(QStringLiteral("brain/selectedMode"),
                                         m_modeCombo->currentText());
                }
                updateModePresentation();
            });
    m_profileCombo = new QComboBox;
    m_profileCombo->addItem(QStringLiteral("Ella"), QStringLiteral("default"));
    connect(m_profileCombo, &QComboBox::currentIndexChanged, this,
            [this]
            {
                auto preferred = m_profileCombo->currentData(Qt::UserRole + 1).toString();
                if (preferred == QStringLiteral("SOL_WITH_ASTRA"))
                {
                    preferred = QStringLiteral("SOL + ASTRA");
                }
                if (!preferred.isEmpty() && m_modeCombo->findText(preferred) >= 0 &&
                    !(m_localOnlyCheck->isChecked() && !m_localOnlyCheck->isEnabled()))
                {
                    m_modeCombo->setCurrentText(preferred);
                }
            });
    m_localOnlyCheck = new QCheckBox(QStringLiteral("Keep this conversation local"));
    m_localOnlyCheck->setToolTip(
        QStringLiteral("Permanently prevents this conversation from entering a cloud prompt"));
    connect(m_localOnlyCheck, &QCheckBox::toggled, this,
            [this](bool enabled)
            {
                if (!enabled && m_modeCombo->currentText() == AdultRoleplayMode)
                {
                    const QSignalBlocker blocker(m_localOnlyCheck);
                    m_localOnlyCheck->setChecked(true);
                    return;
                }
                if (enabled)
                {
                    if (!isLocalMode(m_modeCombo->currentText()))
                    {
                        m_modeCombo->setCurrentText(QStringLiteral("LOCAL"));
                    }
                }
            });
    m_privacyLabel = new QLabel;
    m_privacyLabel->setObjectName("privacyBadge");
    m_privacyLabel->setWordWrap(true);

    layout->addWidget(section);
    layout->addWidget(m_activeBrainLabel);
    layout->addWidget(m_modeCombo);
    layout->addWidget(m_profileCombo);
    layout->addWidget(m_localOnlyCheck);
    layout->addWidget(m_privacyLabel);
    m_modelLabel = new QLabel;
    m_modelLabel->setWordWrap(true);
    m_modelLabel->setObjectName("modelName");
    layout->addWidget(m_modelLabel);
    auto* library = new QPushButton(QStringLiteral("Browse local models  →"));
    library->setObjectName("openModelLibrary");
    connect(library, &QPushButton::clicked, this, &MainWindow::showModelLibrary);
    layout->addWidget(library);
    layout->addSpacing(16);

    auto* memoryTitle = new QLabel(QStringLiteral("Memory"));
    memoryTitle->setObjectName("sectionLabel");
    m_memoryStatus = new QListWidget;
    m_memoryStatus->addItems({QStringLiteral("● Conversation history: SQLite"),
                              QStringLiteral("● LOCAL ONLY filter: enforced"),
                              QStringLiteral("● IPC protocol: v1"),
                              QStringLiteral("● Local socket: protected")});
    m_memoryStatus->setFocusPolicy(Qt::NoFocus);
    m_memoryStatus->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
    m_memoryStatus->setMaximumHeight(150);
    layout->addWidget(memoryTitle);
    layout->addWidget(m_memoryStatus);
    layout->addSpacing(18);

    auto* projectsTitle = new QLabel(QStringLiteral("Project"));
    projectsTitle->setObjectName("sectionLabel");
    m_projectFiles = new QListWidget;
    m_projectFiles->addItems(
        {QStringLiteral("▸ No project open"), QStringLiteral("  Select workspace in Coding mode")});
    m_projectFiles->setFocusPolicy(Qt::NoFocus);
    m_projectFiles->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
    connect(m_projectFiles, &QListWidget::itemDoubleClicked, this,
            [this](QListWidgetItem* item)
            {
                if (!item->data(Qt::UserRole + 1).toBool())
                {
                    runTool(QStringLiteral("files.read"),
                            {{QStringLiteral("path"), item->data(Qt::UserRole).toString()}});
                }
            });
    auto* projectButtons = new QHBoxLayout;
    projectButtons->setSpacing(4);
    auto* openProject = new QPushButton(QStringLiteral("Open"));
    auto* buildProject = new QPushButton(QStringLiteral("Build"));
    auto* testProject = new QPushButton(QStringLiteral("Test"));
    auto* diffProject = new QPushButton(QStringLiteral("Diff"));
    for (auto* button : {openProject, buildProject, testProject, diffProject})
        button->setObjectName("projectAction");
    connect(openProject, &QPushButton::clicked, this, &MainWindow::chooseWorkspace);
    connect(buildProject, &QPushButton::clicked, this,
            [this] { runTool(QStringLiteral("project.build")); });
    connect(testProject, &QPushButton::clicked, this,
            [this] { runTool(QStringLiteral("project.test")); });
    connect(diffProject, &QPushButton::clicked, this,
            [this] { runTool(QStringLiteral("project.diff")); });
    projectButtons->addWidget(openProject);
    projectButtons->addWidget(buildProject);
    projectButtons->addWidget(testProject);
    projectButtons->addWidget(diffProject);
    layout->addWidget(projectsTitle);
    layout->addWidget(m_projectFiles, 1);
    layout->addLayout(projectButtons);

    updateModePresentation();
    return panel;
}

QWidget* MainWindow::buildConversationPanel()
{
    auto* panel = new QWidget;
    panel->setObjectName("conversationPanel");
    auto* layout = new QVBoxLayout(panel);
    layout->setContentsMargins(18, 18, 18, 18);
    layout->setSpacing(12);

    auto* headingRow = new QHBoxLayout;
    auto* heading = new QLabel(QStringLiteral("Conversation"));
    heading->setObjectName("sectionLabel");
    m_scopeLabel = new QLabel(QStringLiteral("ChatGPT cloud"));
    m_scopeLabel->setObjectName("microBadge");
    headingRow->addWidget(heading);
    headingRow->addStretch();
    headingRow->addWidget(m_scopeLabel);
    layout->addLayout(headingRow);

    m_conversation = new QTextBrowser;
    m_conversation->setOpenExternalLinks(false);
    m_conversation->setPlaceholderText(
        QStringLiteral("What’s on your mind?\n\nExplore an idea, work on a project, or choose a "
                       "local model for a private conversation."));
    auto* conversationStage = new QWidget;
    conversationStage->setObjectName("conversationStage");
    auto* stageLayout = new QGridLayout(conversationStage);
    stageLayout->setContentsMargins(0, 0, 0, 0);
    stageLayout->addWidget(m_conversation, 0, 0);
    m_voicePulse = new VoicePulseWidget;
    m_voicePulse->hide();
    stageLayout->addWidget(m_voicePulse, 0, 0, Qt::AlignCenter);
    layout->addWidget(conversationStage, 1);

    auto* inputRow = new QHBoxLayout;
    m_micButton = new QPushButton(QStringLiteral("●"));
    m_micButton->setObjectName("micButton");
    m_micButton->setFixedSize(54, 54);
    m_micButton->setEnabled(false);
    m_micButton->setToolTip(QStringLiteral("Configure whisper.cpp in Settings"));
    connect(m_micButton, &QPushButton::clicked, this,
            [this]
            {
                if (!m_voiceAvailable)
                {
                    return;
                }
                if (m_voiceCapturing)
                {
                    m_brain->stopVoiceCapture();
                    m_micButton->setEnabled(false);
                    m_voiceTelemetry->setText(QStringLiteral("MICROPHONE  ○  TRANSCRIBING\n"
                                                             "TRANSCRIPTION  LOCAL / WHISPER.CPP\n"
                                                             "TTS  NOT CONFIGURED"));
                }
                else
                {
                    m_brain->startVoiceCapture(m_continuousVoice);
                }
            });
    m_input = new QPlainTextEdit;
    m_input->setPlaceholderText(QStringLiteral("Message Ella…  (Ctrl+Enter to send)"));
    m_input->setMaximumHeight(84);
    m_sendButton = new QPushButton(QStringLiteral("Send"));
    m_sendButton->setObjectName("sendButton");
    m_sendButton->setMinimumSize(112, 54);
    m_sendButton->setEnabled(false);
    connect(m_sendButton, &QPushButton::clicked, this, &MainWindow::submitMessage);
    inputRow->addWidget(m_micButton);
    inputRow->addWidget(m_input, 1);
    inputRow->addWidget(m_sendButton);
    layout->addLayout(inputRow);
    auto* hint = new QLabel(
        QStringLiteral("Ctrl + Enter to send  ·  Check the active brain before sharing"));
    hint->setObjectName("composerHint");
    layout->addWidget(hint);

    auto* shortcut = new QShortcut(QKeySequence(QStringLiteral("Ctrl+Return")), this);
    connect(shortcut, &QShortcut::activated, this, &MainWindow::submitMessage);
    return panel;
}

QWidget* MainWindow::buildActivityPanel()
{
    auto* panel = new QWidget;
    panel->setObjectName("sidePanel");
    auto* layout = new QVBoxLayout(panel);
    layout->setContentsMargins(14, 16, 14, 16);

    auto* toolsTitle = new QLabel(QStringLiteral("Activity"));
    toolsTitle->setObjectName("sectionLabel");
    m_toolActivity = new QLabel(QStringLiteral("Waiting for brain handshake…"));
    m_toolActivity->setObjectName("activityCard");
    m_toolActivity->setWordWrap(true);
    m_toolActivity->setAlignment(Qt::AlignTop | Qt::AlignLeft);
    m_toolActivity->setMinimumHeight(110);
    layout->addWidget(toolsTitle);
    layout->addWidget(m_toolActivity);
    layout->addSpacing(18);

    auto* voiceTitle = new QLabel(QStringLiteral("Voice"));
    voiceTitle->setObjectName("sectionLabel");
    m_voiceTelemetry = new QLabel(QStringLiteral("MICROPHONE  ○  UNAVAILABLE\n"
                                                 "TRANSCRIPTION  LOCAL\n"
                                                 "TTS  NOT CONFIGURED"));
    m_voiceTelemetry->setObjectName("telemetry");
    layout->addWidget(voiceTitle);
    layout->addWidget(m_voiceTelemetry);
    layout->addSpacing(18);

    auto* runtimeTitle = new QLabel(QStringLiteral("System"));
    runtimeTitle->setObjectName("sectionLabel");
    m_runtimeTelemetry = new QLabel(QStringLiteral("UI       C++23 / Qt 6\n"
                                                   "BRAIN    C# / .NET 10\n"
                                                   "CHANNEL  UNIX / NDJSON\n"
                                                   "BACKEND  CONNECTING"));
    m_runtimeTelemetry->setObjectName("telemetry");
    layout->addWidget(runtimeTitle);
    layout->addWidget(m_runtimeTelemetry);
    layout->addStretch();

    return panel;
}
#endif

void MainWindow::buildInterface()
{
    setWindowTitle(QStringLiteral("Ella"));
    setMinimumSize(900, 640);
    resize(1420, 880);

    auto* root = new QWidget(this);
    root->setObjectName(QStringLiteral("appRoot"));
    auto* rootLayout = new QVBoxLayout(root);
    rootLayout->setContentsMargins(0, 0, 0, 0);
    rootLayout->setSpacing(0);

    auto* topBar = new QWidget;
    topBar->setObjectName(QStringLiteral("topBar"));
    topBar->setFixedHeight(EllaDesign::Layout::TopBarHeight);
    auto* top = new QHBoxLayout(topBar);
    top->setContentsMargins(18, 8, 18, 8);
    top->setSpacing(10);

    auto* leftToggle = new QToolButton;
    leftToggle->setObjectName(QStringLiteral("drawerToggle"));
    leftToggle->setText(QStringLiteral("☰"));
    leftToggle->setToolTip(QStringLiteral("Conversations and workspaces (Ctrl+L)"));
    connect(leftToggle, &QToolButton::clicked, this, &MainWindow::toggleLeftDrawer);
    auto* brand = new QLabel(QStringLiteral("ELLA"));
    brand->setObjectName(QStringLiteral("brand"));
    auto* brandMark = new QLabel(QStringLiteral("●"));
    brandMark->setObjectName(QStringLiteral("brandMark"));

    m_connectionLabel = new StatusPill(QStringLiteral("Connecting"));
    m_connectionLabel->setObjectName(QStringLiteral("connectionState"));
    m_connectionLabel->setTone(QStringLiteral("warning"));

    m_modeCombo = new QComboBox;
    m_modeCombo->setObjectName(QStringLiteral("brainMode"));
    m_modeCombo->addItem(QStringLiteral("LOCAL"), QStringLiteral("LOCAL"));
    m_modeCombo->addItem(QStringLiteral("SOL"), QStringLiteral("SOL"));
    m_modeCombo->addItem(QStringLiteral("SOL + ASTRA"), QStringLiteral("SOL + ASTRA"));
    if (m_adultRoleplayEnabled)
        m_modeCombo->addItem(QStringLiteral("LOCAL • ADULT"), AdultRoleplayMode);
    m_modeCombo->setMinimumWidth(142);
    m_modeCombo->setMaximumWidth(190);
    m_modeCombo->setSizeAdjustPolicy(QComboBox::AdjustToMinimumContentsLengthWithIcon);
    m_modeCombo->setMinimumContentsLength(12);
    m_profileCombo = new QComboBox;
    m_profileCombo->setObjectName(QStringLiteral("profileSelector"));
    m_profileCombo->addItem(QStringLiteral("Ella"), QStringLiteral("default"));
    m_profileCombo->setMaximumWidth(132);

    m_taskStateLabel = new StatusPill(QStringLiteral("Offline"));
    m_taskStateLabel->setObjectName(QStringLiteral("taskState"));
    m_taskStateLabel->setTone(QStringLiteral("neutral"));

    auto* rightToggle = new QToolButton;
    rightToggle->setObjectName(QStringLiteral("drawerToggle"));
    rightToggle->setText(QStringLiteral("◫"));
    rightToggle->setToolTip(QStringLiteral("Tasks and activity (Ctrl+R)"));
    connect(rightToggle, &QToolButton::clicked, this, &MainWindow::toggleRightDrawer);

    m_rosyDockButton = new QToolButton;
    m_rosyDockButton->setObjectName(QStringLiteral("rosyDockButton"));
    m_rosyDockButton->setIcon(rosyIcon());
    m_rosyDockButton->setIconSize(QSize(20, 20));
    m_rosyDockButton->setToolTip(QStringLiteral("Rosy is in the background · Click to reopen"));
    m_rosyDockButton->setVisible(false);
    connect(m_rosyDockButton, &QToolButton::clicked, this, &MainWindow::showRosyStudio);

    auto* settingsButton = new QToolButton;
    settingsButton->setObjectName(QStringLiteral("settingsButton"));
    settingsButton->setText(QStringLiteral("⋯"));
    settingsButton->setPopupMode(QToolButton::InstantPopup);
    settingsButton->setToolTip(QStringLiteral("Ella menu"));
    auto* settingsMenu = new QMenu(settingsButton);
    auto* rosyAction = settingsMenu->addAction(QStringLiteral("Rosy clip studio"));
    settingsMenu->addSeparator();
    auto* preferencesAction = settingsMenu->addAction(QStringLiteral("Settings"));
    auto* modelsAction = settingsMenu->addAction(QStringLiteral("Local model library"));
    settingsMenu->addSeparator();
    auto* developerMenu = settingsMenu->addMenu(QStringLiteral("Developer"));
    auto* developerAction = developerMenu->addAction(
        QStringLiteral("Diagnostics panel   Ctrl+Shift+D"));
    auto* naturalnessAction = developerMenu->addAction(QStringLiteral("Naturalness Debug"));
    naturalnessAction->setCheckable(true);
    naturalnessAction->setChecked(
        QSettings().value(QStringLiteral("developer/naturalnessDebug"), false).toBool());
    auto* rosyDebugAction = developerMenu->addAction(QStringLiteral("Rosy Editing Debug"));
    rosyDebugAction->setCheckable(true);
    rosyDebugAction->setChecked(
        QSettings().value(QStringLiteral("developer/rosyEditingDebug"), false).toBool());
    settingsButton->setMenu(settingsMenu);
    connect(rosyAction, &QAction::triggered, this, &MainWindow::showRosyStudio);
    connect(preferencesAction, &QAction::triggered, this, &MainWindow::showSettings);
    connect(modelsAction, &QAction::triggered, this, &MainWindow::showModelLibrary);
    connect(developerAction, &QAction::triggered, this, &MainWindow::showDeveloperPanel);
    connect(naturalnessAction, &QAction::toggled, this,
            [this](bool enabled)
            {
                QSettings().setValue(QStringLiteral("developer/naturalnessDebug"), enabled);
                if (m_naturalnessDebugCheck)
                    m_naturalnessDebugCheck->setChecked(enabled);
                if (enabled)
                    showDeveloperPanel();
            });
    connect(rosyDebugAction, &QAction::toggled, this,
            [](bool enabled)
            {
                QSettings().setValue(QStringLiteral("developer/rosyEditingDebug"), enabled);
            });

    top->addWidget(leftToggle);
    top->addWidget(brandMark);
    top->addWidget(brand);
    top->addSpacing(4);
    top->addWidget(m_connectionLabel);
    top->addStretch();
    top->addWidget(m_profileCombo);
    top->addWidget(m_modeCombo);
    top->addSpacing(4);
    top->addWidget(m_taskStateLabel);
    top->addStretch();
    top->addWidget(m_rosyDockButton);
    top->addWidget(rightToggle);
    top->addWidget(settingsButton);
    rootLayout->addWidget(topBar);

    auto* body = new QWidget;
    body->setObjectName(QStringLiteral("body"));
    auto* bodyLayout = new QHBoxLayout(body);
    bodyLayout->setContentsMargins(12, 10, 12, 12);
    bodyLayout->setSpacing(10);
    m_leftDrawer = new AnimatedDrawer(EllaDesign::DrawerWidth);
    m_leftDrawer->setObjectName(QStringLiteral("leftDrawer"));
    m_leftDrawer->setProperty("material", QStringLiteral("standard"));
    m_leftDrawer->setContent(buildStatusPanel());
    m_rightDrawer = new AnimatedDrawer(EllaDesign::DrawerWidth);
    m_rightDrawer->setObjectName(QStringLiteral("rightDrawer"));
    m_rightDrawer->setProperty("material", QStringLiteral("standard"));
    m_rightDrawer->setContent(buildActivityPanel());
    bodyLayout->addWidget(m_leftDrawer);
    bodyLayout->addWidget(buildConversationPanel(), 1);
    bodyLayout->addWidget(m_rightDrawer);
    rootLayout->addWidget(body, 1);
    setCentralWidget(root);

    m_localOnlyCheck = new QCheckBox(this);
    m_localOnlyCheck->setChecked(isLocalMode(selectedBrainMode()));
    m_localOnlyCheck->hide();

    connect(m_modeCombo, &QComboBox::currentIndexChanged, this,
            [this]
            {
                if (m_localOnlyCheck->isChecked() && !m_localOnlyCheck->isEnabled() &&
                    !isLocalMode(selectedBrainMode()))
                {
                    m_modeCombo->setCurrentIndex(findBrainMode(QStringLiteral("LOCAL")));
                    return;
                }
                m_localOnlyCheck->setChecked(isLocalMode(selectedBrainMode()));
                if (qEnvironmentVariableIsEmpty("ELLA_SMOKE_MODE"))
                    QSettings().setValue(QStringLiteral("brain/selectedMode"),
                                         selectedBrainMode());
                if (selectedBrainMode() == AdultRoleplayMode)
                {
                    const auto companionIndex =
                        m_profileCombo->findData(QStringLiteral("companion"));
                    if (companionIndex >= 0)
                        m_profileCombo->setCurrentIndex(companionIndex);
                }
                updateModePresentation();
            });
    connect(m_profileCombo, &QComboBox::currentIndexChanged, this,
            [this]
            {
                const auto profileId = m_profileCombo->currentData().toString();
                if (!profileId.isEmpty() && !m_smokeMode)
                    QSettings().setValue(QStringLiteral("brain/selectedProfile"), profileId);
                if (selectedBrainMode() == AdultRoleplayMode)
                    return;
                auto preferred = m_profileCombo->currentData(Qt::UserRole + 1).toString();
                if (preferred == QStringLiteral("SOL_WITH_ASTRA"))
                    preferred = QStringLiteral("SOL + ASTRA");
                if (!preferred.isEmpty() && findBrainMode(preferred) >= 0 &&
                    !(m_localOnlyCheck->isChecked() && !m_localOnlyCheck->isEnabled()))
                    m_modeCombo->setCurrentIndex(findBrainMode(preferred));
            });

    auto* leftShortcut = new QShortcut(QKeySequence(QStringLiteral("Ctrl+L")), this);
    connect(leftShortcut, &QShortcut::activated, this, &MainWindow::toggleLeftDrawer);
    auto* rightShortcut = new QShortcut(QKeySequence(QStringLiteral("Ctrl+R")), this);
    connect(rightShortcut, &QShortcut::activated, this, &MainWindow::toggleRightDrawer);
    auto* developerShortcut =
        new QShortcut(QKeySequence(QStringLiteral("Ctrl+Shift+D")), this);
    connect(developerShortcut, &QShortcut::activated, this, &MainWindow::showDeveloperPanel);
    updateModePresentation();
}

QWidget* MainWindow::buildStatusPanel()
{
    auto* panel = new QWidget;
    panel->setObjectName(QStringLiteral("drawerContent"));
    auto* layout = new QVBoxLayout(panel);
    layout->setContentsMargins(18, 18, 18, 18);
    layout->setSpacing(12);

    auto* newChat = new QPushButton(QStringLiteral("＋  New conversation"));
    newChat->setObjectName(QStringLiteral("newConversation"));
    connect(newChat, &QPushButton::clicked, this, &MainWindow::startNewConversation);
    layout->addWidget(newChat);
    m_conversationSearch = new QLineEdit;
    m_conversationSearch->setObjectName(QStringLiteral("conversationSearch"));
    m_conversationSearch->setPlaceholderText(QStringLiteral("Search conversations"));
    connect(m_conversationSearch, &QLineEdit::textChanged, this,
            &MainWindow::refreshConversationList);
    layout->addWidget(m_conversationSearch);
    auto* rosy = new QPushButton(QStringLiteral("🌹  Open Rosy clip studio"));
    rosy->setObjectName(QStringLiteral("rosyLauncher"));
    connect(rosy, &QPushButton::clicked, this, &MainWindow::showRosyStudio);
    layout->addWidget(rosy);
    auto* utilities = new QHBoxLayout;
    auto* skills = new QPushButton(QStringLiteral("Skills"));
    skills->setObjectName(QStringLiteral("sidebarUtility"));
    connect(skills, &QPushButton::clicked, this, &MainWindow::showSkills);
    auto* memory = new QPushButton(QStringLiteral("Memory"));
    memory->setObjectName(QStringLiteral("sidebarUtility"));
    connect(memory, &QPushButton::clicked, this, &MainWindow::showMemory);
    utilities->addWidget(skills);
    utilities->addWidget(memory);
    layout->addLayout(utilities);

    auto addSection = [layout](const QString& title)
    {
        auto* label = new QLabel(title);
        label->setObjectName(QStringLiteral("drawerSection"));
        layout->addSpacing(10);
        layout->addWidget(label);
    };
    auto* workspaceHeader = new QHBoxLayout;
    auto* workspaceTitle = new QLabel(QStringLiteral("WORKSPACES"));
    workspaceTitle->setObjectName(QStringLiteral("drawerSection"));
    auto* openWorkspace = new QPushButton(QStringLiteral("＋"));
    openWorkspace->setObjectName(QStringLiteral("compactAction"));
    openWorkspace->setToolTip(QStringLiteral("Add a workspace folder"));
    connect(openWorkspace, &QPushButton::clicked, this, &MainWindow::chooseWorkspace);
    workspaceHeader->addWidget(workspaceTitle);
    workspaceHeader->addStretch();
    workspaceHeader->addWidget(openWorkspace);
    layout->addLayout(workspaceHeader);
    m_workspaceList = new QListWidget;
    m_workspaceList->setObjectName(QStringLiteral("workspaceList"));
    m_workspaceList->setMaximumHeight(132);
    const auto activateWorkspace = [this](QListWidgetItem* item)
    {
        m_workspaceId = item->data(Qt::UserRole).toString();
        m_workspacePath = item->data(Qt::UserRole + 1).toString();
        refreshConversationList();
        if (!m_workspacePath.isEmpty())
            runTool(QStringLiteral("files.list"));
    };
    connect(m_workspaceList, &QListWidget::itemClicked, this, activateWorkspace);
    connect(m_workspaceList, &QListWidget::itemActivated, this,
            [activateWorkspace](QListWidgetItem* item)
            {
                if (QApplication::mouseButtons() == Qt::NoButton)
                    activateWorkspace(item);
            });
    layout->addWidget(m_workspaceList);

    addSection(QStringLiteral("CONVERSATIONS"));
    m_conversationList = new QListWidget;
    m_conversationList->setObjectName(QStringLiteral("conversationList"));
    m_conversationList->setContextMenuPolicy(Qt::CustomContextMenu);
    connect(m_conversationList, &QListWidget::itemClicked, this,
            [this](QListWidgetItem* item)
            { openConversation(item->data(Qt::UserRole).toString()); });
    connect(m_conversationList, &QListWidget::itemActivated, this,
            [this](QListWidgetItem* item)
            {
                if (QApplication::mouseButtons() == Qt::NoButton)
                    openConversation(item->data(Qt::UserRole).toString());
            });
    connect(m_conversationList, &QListWidget::customContextMenuRequested, this,
            [this](const QPoint& point)
            {
                auto* item = m_conversationList->itemAt(point);
                if (!item)
                    return;
                const auto id = item->data(Qt::UserRole).toString();
                QMenu menu(m_conversationList);
                auto* rename = menu.addAction(QStringLiteral("Rename"));
                auto* move = menu.addMenu(QStringLiteral("Move to workspace"));
                auto* general = move->addAction(QStringLiteral("General chats"));
                general->setData(QString());
                for (const auto& value : m_workspaceSummaries)
                {
                    const auto workspace = value.toObject();
                    auto* action = move->addAction(workspace.value("name").toString());
                    action->setData(workspace.value("id").toString());
                }
                menu.addSeparator();
                auto* remove = menu.addAction(QStringLiteral("Delete"));
                auto* chosen = menu.exec(m_conversationList->viewport()->mapToGlobal(point));
                if (chosen == rename)
                {
                    bool ok = false;
                    const auto title = QInputDialog::getText(
                        this, QStringLiteral("Rename conversation"), QStringLiteral("Title"),
                        QLineEdit::Normal, item->data(Qt::UserRole + 2).toString(), &ok);
                    if (ok && !title.trimmed().isEmpty())
                        m_brain->renameConversation(id, title);
                }
                else if (chosen == remove)
                {
                    if (QMessageBox::question(this, QStringLiteral("Delete conversation"),
                            QStringLiteral("Delete this conversation permanently?")) == QMessageBox::Yes)
                        m_brain->deleteConversation(id);
                }
                else if (chosen && chosen->parent() == move)
                {
                    m_brain->moveConversation(id, chosen->data().toString());
                }
            });
    layout->addWidget(m_conversationList, 1);

    auto* openModels = new QPushButton(QStringLiteral("Choose local model"));
    openModels->setObjectName(QStringLiteral("openModelLibrary"));
    connect(openModels, &QPushButton::clicked, this, &MainWindow::showModelLibrary);
    layout->addWidget(openModels);
    m_projectFiles = new QListWidget;
    m_projectFiles->setObjectName(QStringLiteral("projectFiles"));
    m_projectFiles->addItem(QStringLiteral("No workspace open"));
    m_projectFiles->setMaximumHeight(90);
    connect(m_projectFiles, &QListWidget::itemDoubleClicked, this,
            [this](QListWidgetItem* item)
            {
                if (!item->data(Qt::UserRole + 1).toBool() && item->data(Qt::UserRole).isValid())
                    runTool(QStringLiteral("files.read"),
                            {{QStringLiteral("path"), item->data(Qt::UserRole).toString()}});
            });
    m_projectFiles->hide();
    return panel;
}

QWidget* MainWindow::buildConversationPanel()
{
    auto* panel = new QWidget;
    panel->setObjectName(QStringLiteral("mainStage"));
    panel->setProperty("material", QStringLiteral("subtle"));
    auto* layout = new QVBoxLayout(panel);
    layout->setContentsMargins(24, 14, 24, 18);
    layout->setSpacing(8);

    auto* privacyRow = new QHBoxLayout;
    privacyRow->addStretch();
    m_scopeLabel = new QLabel(QStringLiteral("Cloud • ChatGPT"));
    m_scopeLabel->setObjectName(QStringLiteral("privacyIndicator"));
    privacyRow->addWidget(m_scopeLabel);
    privacyRow->addStretch();
    layout->addLayout(privacyRow);

    m_heroArea = new QWidget;
    m_heroArea->setObjectName(QStringLiteral("heroArea"));
    auto* hero = new QVBoxLayout(m_heroArea);
    hero->setContentsMargins(0, 0, 0, 0);
    hero->setSpacing(2);
    m_ellaCore = new EllaCoreWidget;
    m_ellaCore->setObjectName(QStringLiteral("ellaCore"));
    hero->addWidget(m_ellaCore, 1, Qt::AlignCenter);
    m_greetingLabel = new QLabel(QStringLiteral("What’s on your mind, Lopking?"));
    m_greetingLabel->setObjectName(QStringLiteral("greeting"));
    m_greetingLabel->setAlignment(Qt::AlignCenter);
    m_stateCaption = new QLabel(QStringLiteral("Ella is ready"));
    m_stateCaption->setObjectName(QStringLiteral("stateCaption"));
    m_stateCaption->setAlignment(Qt::AlignCenter);
    m_privacyLabel = new QLabel;
    m_privacyLabel->setObjectName(QStringLiteral("heroPrivacy"));
    m_privacyLabel->setAlignment(Qt::AlignCenter);
    m_activeBrainLabel = new QLabel;
    m_activeBrainLabel->setObjectName(QStringLiteral("activeBrain"));
    m_activeBrainLabel->hide();
    m_modelLabel = new QLabel;
    m_modelLabel->hide();
    hero->addWidget(m_greetingLabel);
    hero->addWidget(m_stateCaption);
    hero->addWidget(m_privacyLabel);
    layout->addWidget(m_heroArea, 3);

    m_conversation = new ConversationView;
    m_conversation->setPlaceholderText(QStringLiteral("Start a conversation with Ella."));
    m_conversation->hide();
    layout->addWidget(m_conversation, 5);

    m_composer = new QWidget;
    m_composer->setObjectName(QStringLiteral("composer"));
    m_composer->setProperty("material", QStringLiteral("strong"));
    auto* inputRow = new QHBoxLayout(m_composer);
    inputRow->setContentsMargins(8, 8, 8, 8);
    inputRow->setSpacing(6);
    auto makeUtility = [this](const QString& text, const QString& tooltip)
    {
        auto* button = new QPushButton(text, m_composer);
        button->setObjectName(QStringLiteral("composerUtility"));
        button->setFixedSize(40, 40);
        button->setToolTip(tooltip);
        return button;
    };
    m_micButton = makeUtility(QStringLiteral("●"), QStringLiteral("Configure whisper.cpp in Settings"));
    m_micButton->setObjectName(QStringLiteral("micButton"));
    m_micButton->setEnabled(false);
    auto* attach = makeUtility(QStringLiteral("＋"), QStringLiteral("Attachments are not connected yet"));
    attach->setEnabled(false);
    auto* camera = makeUtility(QStringLiteral("◎"), QStringLiteral("Camera perception is not connected yet"));
    camera->setEnabled(false);
    m_input = new QPlainTextEdit;
    m_input->setObjectName(QStringLiteral("messageInput"));
    m_input->setPlaceholderText(QStringLiteral("Message Ella…"));
    m_input->setMinimumHeight(48);
    m_input->setMaximumHeight(84);
    m_input->installEventFilter(this);
    m_stopButton = new QPushButton(QStringLiteral("Stop"));
    m_stopButton->setObjectName(QStringLiteral("stopButton"));
    m_stopButton->setMinimumSize(72, 44);
    m_stopButton->hide();
    connect(m_stopButton, &QPushButton::clicked, this, &MainWindow::stopGeneration);
    m_sendButton = new QPushButton(QStringLiteral("↑"));
    m_sendButton->setObjectName(QStringLiteral("sendButton"));
    m_sendButton->setFixedSize(44, 44);
    m_sendButton->setEnabled(false);
    connect(m_sendButton, &QPushButton::clicked, this, &MainWindow::submitMessage);
    connect(m_micButton, &QPushButton::clicked, this,
            [this]
            {
                if (!m_voiceAvailable)
                    return;
                if (m_voiceCapturing)
                {
                    m_brain->stopVoiceCapture();
                    m_micButton->setEnabled(false);
                    setPresentationState(PresentationState::Transcribing,
                                         QStringLiteral("Ella is transcribing locally"));
                }
                else
                    m_brain->startVoiceCapture(m_continuousVoice);
            });
    inputRow->addWidget(m_micButton);
    inputRow->addWidget(attach);
    inputRow->addWidget(camera);
    inputRow->addWidget(m_input, 1);
    inputRow->addWidget(m_stopButton);
    inputRow->addWidget(m_sendButton);
    layout->addWidget(m_composer);
    auto* hint = new QLabel(QStringLiteral("Ctrl+Enter to send  •  Shift+Enter for a new line"));
    hint->setObjectName(QStringLiteral("composerHint"));
    hint->setAlignment(Qt::AlignCenter);
    layout->addWidget(hint);

    auto* shortcut = new QShortcut(QKeySequence(QStringLiteral("Ctrl+Return")), this);
    connect(shortcut, &QShortcut::activated, this, &MainWindow::submitMessage);
    return panel;
}

QWidget* MainWindow::buildActivityPanel()
{
    auto* panel = new QWidget;
    panel->setObjectName(QStringLiteral("drawerContent"));
    auto* layout = new QVBoxLayout(panel);
    layout->setContentsMargins(18, 18, 18, 18);
    layout->setSpacing(12);
    auto* heading = new QLabel(QStringLiteral("ELLA AT WORK"));
    heading->setObjectName(QStringLiteral("eyebrow"));
    layout->addWidget(heading);
    m_toolActivity = new QLabel(QStringLiteral("Connecting to Ella’s brain…"));
    m_toolActivity->setObjectName(QStringLiteral("friendlyActivity"));
    m_toolActivity->setWordWrap(true);
    layout->addWidget(m_toolActivity);
    layout->addStretch();

    // These remain live data sources but are only rendered in the developer panel.
    m_voiceTelemetry = new QLabel(QStringLiteral("Microphone unavailable"), this);
    m_voiceTelemetry->hide();
    m_runtimeTelemetry = new QLabel(QStringLiteral("Backend connecting"), this);
    m_runtimeTelemetry->hide();
    return panel;
}

#if 0
void MainWindow::applyTheme()
{
    setStyleSheet(QStringLiteral(R"(
        * { font-family: "Inter", "Noto Sans", sans-serif; color: #d7dee8; font-size: 12px; }
        QWidget { background: transparent; }
        QMainWindow, QDialog, #appRoot { background: #0d1117; }
        QLabel { border: none; }
        QPushButton, QToolButton { background: #1b222c; border: 1px solid #303946;
            border-radius: 7px; padding: 8px 12px; color: #d7dee8; }
        QPushButton:hover, QToolButton:hover { background: #242d38; border-color: #4c5968; }
        QPushButton:disabled { color: #626d7b; background: #151a21; border-color: #242b34; }
        QLineEdit, QSpinBox { background: #11161d; border: 1px solid #303946; border-radius: 7px; padding: 9px; }
        QLineEdit:focus, QPlainTextEdit:focus { border: 1px solid #579b93; }
        QScrollArea { border: none; }
        QScrollBar:vertical { background: #11161d; width: 8px; margin: 0; }
        QScrollBar::handle:vertical { background: #3b4552; border-radius: 4px; min-height: 30px; }
        QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical { height: 0; }
        #libraryTitle { font-size: 24px; font-weight: 600; color: #eef2f7; }
        #libraryButton, #openModelLibrary { color: #8bd0c7; border-color: #355c58; }
        #projectAction { padding: 7px 6px; font-size: 10px; }
        #modelName { color: #8d99a8; font-size: 11px; padding: 7px 0; }
        #composerHint { color: #6f7987; font-size: 10px; }
        #brand { color: #eef2f7; font-size: 24px; font-weight: 650; }
        #subtitle { color: #7b8795; font-size: 11px; }
        #sectionLabel { color: #9aa6b4; font-size: 11px; font-weight: 600; }
        #connectionState { color: #b89455; font-size: 11px; font-weight: 600; padding: 0 5px; }
        #connectionState[online="true"] { color: #65b7a8; }
        #settingsButton { background: transparent; }
        #sidePanel, #conversationPanel { background: #131922; border: 1px solid #252e39; border-radius: 12px; }
        #activeBrain { background: #171f29; border: 1px solid #34404c; border-radius: 9px;
                       color: #9edbd3; font-size: 21px; font-weight: 650; padding: 18px 12px; margin: 7px 0; }
        #privacyBadge, #microBadge { background: #17231f; border: 1px solid #284039;
            border-radius: 6px; color: #8bc9bf; padding: 7px; font-size: 10px; font-weight: 600; }
        #activityCard { background: #10151c; border: 1px solid #252e39; border-radius: 7px; padding: 12px; color: #9ba7b5; }
        #telemetry { color: #8b97a5; font-family: "Noto Sans Mono", monospace; }
        QTextBrowser, QPlainTextEdit, QListWidget, QComboBox { background: #10151c; border: 1px solid #2a333e;
            border-radius: 7px; padding: 9px; selection-background-color: #315851; }
        QTextBrowser { font-size: 15px; padding: 24px; border: none; background: #131922; }
        QListWidget { color: #9aa6b4; }
        QListWidget::item { padding: 5px; }
        #localModelList::item { padding: 12px; }
        QListWidget::item:selected { background: #263e3b; color: #d9eee9; border-radius: 5px; }
        QComboBox QAbstractItemView { background: #171e27; selection-background-color: #315851; }
        QComboBox::drop-down { border: none; width: 24px; }
        #sendButton { background: #579b93; color: #0b1214; border: none; font-weight: 650; }
        #sendButton:hover { background: #6fb1a8; }
        #sendButton:disabled { background: #26322f; color: #62706e; }
        #micButton { background: #171e27; border: 1px solid #34404c; border-radius: 27px; color: #79bdb4; font-size: 15px; }
        QSplitter::handle { background: transparent; width: 9px; }
        QToolTip { background: #171e27; color: #d7dee8; border: 1px solid #3c4653; }
    )"));
}
#endif

#if 0
void MainWindow::applyTheme()
{
    setStyleSheet(QStringLiteral(R"(
        * { font-family: "Inter", "Noto Sans", sans-serif; color: #e7edf3; font-size: 13px; }
        QMainWindow, QDialog, #appRoot, #body { background: #0b0f14; }
        QWidget { background: transparent; }
        QLabel { border: none; }
        #topBar { background: #0e141b; border-bottom: 1px solid rgba(135,155,175,28); }
        #brand { font-size: 17px; font-weight: 750; letter-spacing: 3px; color: #f0f6fa; }
        #brandMark { color: #70d7c2; font-size: 8px; }
        #drawerToggle, #settingsButton { background: transparent; border: none; border-radius: 8px;
            min-width: 34px; min-height: 34px; color: #9eabb8; font-size: 17px; }
        #drawerToggle:hover, #settingsButton:hover { background: rgba(128,150,170,22); color: #eef4f7; }
        #statusPill, #connectionState, #taskState { background: rgba(120,140,160,16);
            border: 1px solid rgba(130,155,175,32); border-radius: 10px; padding: 5px 10px;
            color: #aab6c1; font-size: 11px; font-weight: 600; }
        #connectionState[tone="success"], #taskState[tone="success"] { color: #70d7c2; background: rgba(60,160,140,20); }
        #connectionState[tone="warning"], #taskState[tone="warning"] { color: #d7aa62; }
        #connectionState[tone="error"], #taskState[tone="error"] { color: #c96f74; }
        #brainMode { background: #121a23; border: 1px solid rgba(130,155,175,42);
            border-radius: 10px; padding: 7px 28px 7px 12px; font-size: 12px; font-weight: 650; }
        QComboBox::drop-down { border: none; width: 24px; }
        QComboBox QAbstractItemView { background: #17212b; border: 1px solid #2a3540;
            selection-background-color: #284a46; padding: 5px; }
        #drawer { background: #101720; border: 1px solid rgba(130,155,175,28); border-radius: 14px; }
        #drawerContent { background: transparent; }
        #mainStage { background: #0d131a; border: 1px solid rgba(130,155,175,22); border-radius: 18px; }
        #eyebrow, #drawerSection { color: #748392; font-size: 10px; font-weight: 700; letter-spacing: 1.4px; }
        #drawerSection { margin-top: 5px; }
        #mutedText, #activityDetail { color: #8794a2; font-size: 12px; }
        #friendlyActivity { color: #dce5ec; font-size: 15px; padding: 14px 0; }
        #conversationHistoryItem { text-align: left; color: #7f8b98; }
        #conversationSearch { padding: 8px 10px; }
        #sidebarUtility { text-align: left; }
        #workspaceList, #conversationList { border: none; background: transparent; padding: 2px; }
        #conversationList::item { padding: 8px 6px; }
        #greeting { color: #eef4f7; font-size: 25px; font-weight: 520; margin-top: 4px; }
        #stateCaption { color: #9b8cff; font-size: 12px; margin-top: 5px; }
        #heroPrivacy { color: #82909d; font-size: 11px; margin: 4px 0 8px 0; }
        #privacyIndicator { background: rgba(65,145,130,16); border: 1px solid rgba(100,205,185,34);
            border-radius: 9px; color: #8ccfc3; padding: 5px 10px; font-size: 10px; }
        #conversationView { background: transparent; border: none; padding: 16px 10%; selection-background-color: #315851; }
        #composer { background: #141c25; border: 1px solid rgba(145,165,185,38); border-radius: 16px; }
        #messageInput { background: transparent; border: none; padding: 8px; font-size: 14px; selection-background-color: #315851; }
        #messageInput:focus { border: none; }
        #composerUtility, #micButton { background: transparent; border: none; border-radius: 20px; color: #9aa8b5; font-size: 16px; }
        #composerUtility:hover, #micButton:hover { background: rgba(130,155,175,22); color: #70d7c2; }
        #composerUtility:disabled { color: #44505c; }
        #sendButton { background: #70d7c2; color: #08110f; border: none; border-radius: 12px; font-size: 20px; font-weight: 700; }
        #sendButton:hover { background: #8ae5d2; }
        #sendButton:disabled { background: #293a3a; color: #61716e; }
        #stopButton { background: rgba(201,111,116,24); color: #df9a9e; border: 1px solid rgba(201,111,116,70); border-radius: 10px; }
        #composerHint { color: #596673; font-size: 10px; }
        QPushButton, QToolButton { background: #17212b; border: 1px solid rgba(135,155,175,38);
            border-radius: 9px; padding: 9px 11px; color: #cbd4dc; }
        QPushButton:hover, QToolButton:hover { background: #1d2934; border-color: rgba(112,215,194,80); }
        QPushButton:focus, QToolButton:focus, QComboBox:focus, QListWidget:focus, QPlainTextEdit:focus {
            border: 1px solid #70d7c2; }
        QPushButton:disabled { color: #53606d; background: #121820; }
        #newConversation { background: rgba(112,215,194,16); border-color: rgba(112,215,194,52); color: #9ce5d7; text-align: left; }
        #rosyLauncher { background: rgba(200,82,120,18); border-color: rgba(222,103,142,65); color: #f0a1ba; text-align: left; }
        #rosyTitle { color: #f28fb0; font-size: 30px; font-weight: 800; letter-spacing: 5px; }
        #rosyNote { color: #e2a4b8; background: #1b1116; border: 1px solid rgba(222,103,142,52); border-radius: 9px; padding: 10px; }
        #rosyGenerate { background: #d45c84; color: #16090e; border: none; font-size: 14px; font-weight: 750; padding: 12px; }
        #rosyGenerate:hover { background: #e8759b; }
        #rosyGenerate:disabled { background: #392530; color: #75616a; }
        #rosyStatus { color: #d7b6c1; }
        #rosyPreviewCard { background: #111821; border: 1px solid rgba(222,103,142,48); border-radius: 11px; }
        #rosyThumbnail { background: #090d12; border: 1px solid rgba(135,155,175,34); border-radius: 8px; color: #65717d; }
        #rosyPreviewTitle { color: #edf3f7; font-size: 16px; font-weight: 700; }
        QProgressBar { background: #101720; border: 1px solid rgba(135,155,175,34); border-radius: 7px; text-align: center; }
        QProgressBar::chunk { background: #d45c84; border-radius: 6px; }
        #compactAction { padding: 6px; font-size: 10px; }
        QListWidget, QPlainTextEdit, QLineEdit, QSpinBox { background: #101720; border: 1px solid rgba(135,155,175,34);
            border-radius: 9px; padding: 8px; selection-background-color: #294a46; }
        QListWidget::item { padding: 5px; color: #8f9ca9; }
        QListWidget::item:selected { background: rgba(112,215,194,22); color: #dcebe7; border-radius: 6px; }
        #projectFiles, #memoryStatus { border: none; background: rgba(6,10,14,28); }
        QScrollArea { border: none; }
        QScrollBar:vertical { background: transparent; width: 8px; }
        QScrollBar::handle:vertical { background: #34414e; border-radius: 4px; min-height: 30px; }
        QScrollBar::add-line:vertical, QScrollBar::sub-line:vertical { height: 0; }
        QToolTip { background: #17212b; color: #e7edf3; border: 1px solid #33404c; padding: 6px; }
        #libraryTitle { font-size: 24px; font-weight: 600; }
        #libraryButton, #openModelLibrary { color: #8bd0c7; border-color: #355c58; }
        #localModelList::item { padding: 12px; }
        #settingsNote { color: #8794a2; }
    )"));
}
#endif

void MainWindow::applyTheme()
{
    setStyleSheet(EllaTheme::applicationStyleSheet());
}

void MainWindow::setPresentationState(PresentationState state, const QString& friendlyActivity)
{
    m_presentationState = state;
    if (m_ellaCore)
        m_ellaCore->setPresentationState(state);
    if (m_stateCaption)
        m_stateCaption->setText(presentationStateName(state));
    if (m_micButton)
    {
        const auto active = state == PresentationState::Listening ||
                            state == PresentationState::Speaking;
        m_micButton->setProperty("active", active);
        m_micButton->style()->unpolish(m_micButton);
        m_micButton->style()->polish(m_micButton);
    }
    if (m_taskStateLabel)
    {
        m_taskStateLabel->setText(presentationStateName(state));
        const auto tone = state == PresentationState::Error || state == PresentationState::Offline
                              ? QStringLiteral("error")
                          : state == PresentationState::Acting ||
                                    state == PresentationState::WaitingForPermission
                              ? QStringLiteral("warning")
                          : state == PresentationState::Idle
                              ? QStringLiteral("success")
                              : QStringLiteral("neutral");
        m_taskStateLabel->setTone(tone);
    }
    if (!friendlyActivity.isEmpty() && m_toolActivity)
        m_toolActivity->setText(friendlyActivity);
}

void MainWindow::setConversationActive(bool active)
{
    if (m_conversationActive == active)
        return;
    m_conversationActive = active;
    m_conversation->setVisible(active);
    m_greetingLabel->setVisible(!active);
    m_ellaCore->setCompact(active);
    m_heroArea->setMaximumHeight(active ? 128 : QWIDGETSIZE_MAX);
    m_heroArea->setMinimumHeight(active ? 104 : 260);
}

void MainWindow::toggleLeftDrawer()
{
    if (m_leftDrawer)
        m_leftDrawer->setOpen(!m_leftDrawer->isOpen());
}

void MainWindow::toggleRightDrawer()
{
    if (m_rightDrawer)
        m_rightDrawer->setOpen(!m_rightDrawer->isOpen());
}

void MainWindow::showRosyStudio()
{
    if (!m_rosyDialog)
    {
        m_rosyDialog = new QDialog(this);
        m_rosyDialog->setObjectName(QStringLiteral("rosyStudio"));
        m_rosyDialog->setWindowTitle(QStringLiteral("Rosy · Ella’s clip studio"));
        m_rosyDialog->setWindowFlag(Qt::WindowMinimizeButtonHint, true);
        m_rosyDialog->setMinimumSize(620, 520);
        m_rosyDialog->resize(760, 700);
        m_rosyDialog->setSizeGripEnabled(true);
        m_rosyDialog->installEventFilter(this);

        auto* shell = new QVBoxLayout(m_rosyDialog);
        shell->setContentsMargins(16, 12, 16, 14);
        shell->setSpacing(8);

        auto* header = new QHBoxLayout;
        header->setContentsMargins(2, 0, 0, 0);

        auto* title = new QLabel(QStringLiteral("ROSY"));
        title->setObjectName(QStringLiteral("rosyTitle"));
        auto* background = new QToolButton;
        background->setObjectName(QStringLiteral("rosyBackgroundButton"));
        background->setIcon(style()->standardIcon(QStyle::SP_TitleBarMinButton));
        background->setToolTip(
            QStringLiteral("Send Rosy to the background; clipping continues"));
        connect(background, &QToolButton::clicked, this,
                &MainWindow::hideRosyStudioToBackground);
        header->addWidget(title);
        header->addStretch();
        header->addWidget(background);
        shell->addLayout(header);

        auto* scroll = new QScrollArea;
        scroll->setObjectName(QStringLiteral("rosyScroll"));
        scroll->setWidgetResizable(true);
        scroll->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
        scroll->setFrameShape(QFrame::NoFrame);
        auto* content = new QWidget;
        content->setObjectName(QStringLiteral("rosyScrollContent"));
        auto* layout = new QVBoxLayout(content);
        layout->setContentsMargins(4, 2, 4, 4);
        layout->setSpacing(9);

        auto* intro = new QLabel(QStringLiteral(
            "Give Ella a YouTube link, direct media link, or local video. Rosy creates private, vertical "
            "MP4 clips and keeps them on this computer."));
        intro->setObjectName(QStringLiteral("mutedText"));
        intro->setWordWrap(true);
        layout->addWidget(intro);

        auto* sourceLabel = new QLabel(QStringLiteral("VIDEO SOURCE"));
        sourceLabel->setObjectName(QStringLiteral("drawerSection"));
        layout->addWidget(sourceLabel);
        auto* sourceRow = new QHBoxLayout;
        m_rosySource = new QLineEdit;
        m_rosySource->setObjectName(QStringLiteral("rosySource"));
        m_rosySource->setPlaceholderText(
            QStringLiteral("Paste a YouTube link or choose a local file"));
        auto* browse = new QPushButton(QStringLiteral("Choose video"));
        connect(browse, &QPushButton::clicked, m_rosyDialog,
                [this]
                {
                    const auto path = QFileDialog::getOpenFileName(
                        m_rosyDialog, QStringLiteral("Choose a video for Rosy"), {},
                        QStringLiteral("Videos (*.mp4 *.mov *.mkv *.webm *.m4v);;All files (*)"));
                    if (!path.isEmpty())
                        m_rosySource->setText(path);
                });
        sourceRow->addWidget(m_rosySource, 1);
        sourceRow->addWidget(browse);
        layout->addLayout(sourceRow);

        auto* previewCard = new QWidget;
        previewCard->setObjectName(QStringLiteral("rosyPreviewCard"));
        auto* previewLayout = new QHBoxLayout(previewCard);
        previewLayout->setContentsMargins(10, 10, 10, 10);
        m_rosyThumbnail = new QLabel;
        m_rosyThumbnail->setObjectName(QStringLiteral("rosyThumbnail"));
        m_rosyThumbnail->setFixedSize(160, 90);
        m_rosyThumbnail->setAlignment(Qt::AlignCenter);
        m_rosyThumbnail->setText(QStringLiteral("Paste a link"));
        auto* previewText = new QVBoxLayout;
        m_rosyPreviewTitle = new QLabel(QStringLiteral("No video linked yet"));
        m_rosyPreviewTitle->setObjectName(QStringLiteral("rosyPreviewTitle"));
        m_rosyPreviewTitle->setWordWrap(true);
        m_rosyPreviewDetails = new QLabel(
            QStringLiteral("The title, channel, duration, and thumbnail will appear here."));
        m_rosyPreviewDetails->setObjectName(QStringLiteral("mutedText"));
        m_rosyPreviewDetails->setWordWrap(true);
        previewText->addStretch();
        previewText->addWidget(m_rosyPreviewTitle);
        previewText->addWidget(m_rosyPreviewDetails);
        previewText->addStretch();
        previewLayout->addWidget(m_rosyThumbnail);
        previewLayout->addLayout(previewText, 1);
        layout->addWidget(previewCard);

        m_rosyPreviewTimer = new QTimer(m_rosyDialog);
        m_rosyPreviewTimer->setSingleShot(true);
        m_rosyPreviewTimer->setInterval(650);
        connect(m_rosyPreviewTimer, &QTimer::timeout, this, &MainWindow::requestRosyPreview);
        connect(m_rosySource, &QLineEdit::textChanged, this,
                [this]
                {
                    m_rosyPreviewRequestId.clear();
                    m_rosyThumbnail->setPixmap({});
                    m_rosyThumbnail->setText(QStringLiteral("Linking…"));
                    m_rosyPreviewTitle->setText(QStringLiteral("Checking video…"));
                    m_rosyPreviewDetails->setText(QStringLiteral("Rosy is reading the link."));
                    if (m_rosyGenerate)
                        m_rosyGenerate->setEnabled(false);
                    m_rosyPreviewTimer->start();
                });

        auto* options = new QFormLayout;
        m_rosyClipCount = new QSpinBox;
        m_rosyClipCount->setRange(1, 10);
        m_rosyClipCount->setValue(5);
        m_rosyClipCount->setSuffix(QStringLiteral(" clips"));
        m_rosyClipSeconds = new QSpinBox;
        m_rosyClipSeconds->setRange(10, 90);
        m_rosyClipSeconds->setValue(30);
        m_rosyClipSeconds->setSuffix(QStringLiteral(" seconds"));
        options->addRow(QStringLiteral("How many"), m_rosyClipCount);
        options->addRow(QStringLiteral("Clip length"), m_rosyClipSeconds);
        m_rosyPreset = new QComboBox;
        m_rosyPreset->addItems({QStringLiteral("TikTok"), QStringLiteral("Clean"),
                                QStringLiteral("Podcast"), QStringLiteral("Gaming"),
                                QStringLiteral("Aggressive Viral")});
        options->addRow(QStringLiteral("Editing preset"), m_rosyPreset);

        auto* captionRow = new QWidget;
        auto* captionLayout = new QHBoxLayout(captionRow);
        captionLayout->setContentsMargins(0, 0, 0, 0);
        captionLayout->setSpacing(8);
        m_rosyCaptionStyle = new QComboBox;
        m_rosyCaptionStyle->addItems({QStringLiteral("TikTok Dynamic"),
                                      QStringLiteral("Clean"), QStringLiteral("Off")});
        m_rosyCaptionAnimation = new QComboBox;
        m_rosyCaptionAnimation->addItems({QStringLiteral("Pop"), QStringLiteral("Scale"),
                                          QStringLiteral("Bounce-lite"), QStringLiteral("None")});
        m_rosyCaptionHighlight = new QComboBox;
        m_rosyCaptionHighlight->addItem(QStringLiteral("Green Highlight"), QStringLiteral("#39E75F"));
        m_rosyCaptionHighlight->addItem(QStringLiteral("Lavender"), QStringLiteral("#D2C3F6"));
        m_rosyCaptionHighlight->addItem(QStringLiteral("White"), QStringLiteral("#FFFFFF"));
        m_rosyCaptionWords = new QComboBox;
        m_rosyCaptionWords->addItem(QStringLiteral("3 words"), 3);
        m_rosyCaptionWords->addItem(QStringLiteral("4 words"), 4);
        m_rosyCaptionWords->addItem(QStringLiteral("5 words"), 5);
        m_rosyCaptionWords->setCurrentIndex(1);
        captionLayout->addWidget(m_rosyCaptionStyle, 2);
        captionLayout->addWidget(m_rosyCaptionHighlight, 1);
        captionLayout->addWidget(m_rosyCaptionAnimation, 1);
        captionLayout->addWidget(m_rosyCaptionWords, 1);
        options->addRow(QStringLiteral("Captions"), captionRow);
        m_rosyCaptionPosition = new QComboBox;
        m_rosyCaptionPosition->addItems({QStringLiteral("Lower Center"), QStringLiteral("Center")});
        options->addRow(QStringLiteral("Caption position"), m_rosyCaptionPosition);
        m_rosyCaptions = new QCheckBox;
        m_rosyCaptions->setVisible(false);
        m_rosyCaptions->setChecked(m_rosyCaptionsAvailable);
        connect(m_rosyCaptionStyle, &QComboBox::currentTextChanged, m_rosyDialog,
                [this](const QString& style)
                {
                    m_rosyCaptions->setChecked(
                        m_rosyCaptionsAvailable && style != QStringLiteral("Off"));
                });

        m_rosyFramingMode = new QComboBox;
        m_rosyFramingMode->addItems({QStringLiteral("Adaptive"), QStringLiteral("Balanced"),
                                      QStringLiteral("Fit with Background"),
                                      QStringLiteral("Full Portrait")});
        m_rosyFramingMode->setToolTip(QStringLiteral(
            "Adaptive preserves context for landscape videos and fills portrait sources. "
            "Full Portrait uses the tightest crop."));
        options->addRow(QStringLiteral("Framing"), m_rosyFramingMode);

        auto* editToggles = new QWidget;
        auto* editToggleLayout = new QHBoxLayout(editToggles);
        editToggleLayout->setContentsMargins(0, 0, 0, 0);
        m_rosySmartReframe = new QCheckBox(QStringLiteral("Smart Reframe"));
        m_rosySmartReframe->setChecked(true);
        m_rosyRemoveDeadAir = new QCheckBox(QStringLiteral("Remove Dead Air"));
        m_rosyRemoveDeadAir->setChecked(true);
        m_rosyKeywordEmphasis = new QCheckBox(QStringLiteral("Keyword Emphasis"));
        m_rosyKeywordEmphasis->setChecked(true);
        editToggleLayout->addWidget(m_rosySmartReframe);
        editToggleLayout->addWidget(m_rosyRemoveDeadAir);
        editToggleLayout->addWidget(m_rosyKeywordEmphasis);
        editToggleLayout->addStretch();
        options->addRow(QStringLiteral("Automatic editing"), editToggles);

        auto* pacingRow = new QWidget;
        auto* pacingLayout = new QHBoxLayout(pacingRow);
        pacingLayout->setContentsMargins(0, 0, 0, 0);
        pacingLayout->setSpacing(8);
        m_rosyFillerCleanup = new QComboBox;
        m_rosyFillerCleanup->addItems(
            {QStringLiteral("Light"), QStringLiteral("Off"), QStringLiteral("Aggressive")});
        m_rosyZoomPreset = new QComboBox;
        m_rosyZoomPreset->addItems(
            {QStringLiteral("Subtle"), QStringLiteral("Dynamic"), QStringLiteral("Off")});
        pacingLayout->addWidget(new QLabel(QStringLiteral("Filler cleanup")));
        pacingLayout->addWidget(m_rosyFillerCleanup);
        pacingLayout->addSpacing(12);
        pacingLayout->addWidget(new QLabel(QStringLiteral("Punch-in zooms")));
        pacingLayout->addWidget(m_rosyZoomPreset);
        pacingLayout->addStretch();
        options->addRow(QStringLiteral("Pacing"), pacingRow);
        m_rosySemanticRanking =
            new QCheckBox(QStringLiteral("Let Ella rank candidates by what was said"));
        m_rosySemanticRanking->setChecked(m_rosyCaptionsAvailable);
        m_rosySemanticRanking->setEnabled(m_rosyCaptionsAvailable);
        m_rosySemanticRanking->setToolTip(QStringLiteral(
            "Uses the selected brain. LOCAL stays on-device; SOL modes send candidate "
            "transcripts through Ella’s existing ChatGPT/Codex connection."));
        options->addRow(QStringLiteral("Ella ranking"), m_rosySemanticRanking);
        layout->addLayout(options);

        auto* rights = new QLabel(QStringLiteral(
            "YouTube watch, Shorts, and youtu.be links are supported. Rosy imports the source "
            "privately, generates your clips, then removes the temporary source file."));
        rights->setObjectName(QStringLiteral("rosyNote"));
        rights->setWordWrap(true);
        layout->addWidget(rights);

        m_rosyGenerate = new QPushButton(QStringLiteral("Generate clips with Rosy"));
        m_rosyGenerate->setObjectName(QStringLiteral("rosyGenerate"));
        m_rosyGenerate->setEnabled(false);
        connect(m_rosyGenerate, &QPushButton::clicked, this, &MainWindow::startRosyJob);
        layout->addWidget(m_rosyGenerate);

        m_rosyProgress = new QProgressBar;
        m_rosyProgress->setRange(0, 100);
        m_rosyProgress->setValue(0);
        m_rosyProgress->setTextVisible(true);
        layout->addWidget(m_rosyProgress);
        m_rosyStatus = new QLabel(
            m_rosyAvailable ? QStringLiteral("Rosy is ready")
                            : QStringLiteral("Rosy needs ffmpeg and ffprobe"));
        m_rosyStatus->setObjectName(QStringLiteral("rosyStatus"));
        m_rosyStatus->setWordWrap(true);
        layout->addWidget(m_rosyStatus);

        auto* resultHeader = new QHBoxLayout;
        auto* resultLabel = new QLabel(QStringLiteral("GENERATED CLIPS"));
        resultLabel->setObjectName(QStringLiteral("drawerSection"));
        resultHeader->addWidget(resultLabel);
        resultHeader->addStretch();
        auto* previousClip = new QPushButton(QStringLiteral("← Previous"));
        previousClip->setObjectName(QStringLiteral("rosyResultAction"));
        auto* nextClip = new QPushButton(QStringLiteral("Next →"));
        nextClip->setObjectName(QStringLiteral("rosyResultAction"));
        m_rosyOpenFolder = new QPushButton(QStringLiteral("Open clips folder"));
        m_rosyOpenFolder->setObjectName(QStringLiteral("rosyResultAction"));
        m_rosyOpenFolder->setEnabled(false);
        connect(m_rosyOpenFolder, &QPushButton::clicked, m_rosyDialog,
                [this]
                {
                    const auto folder = m_rosyOpenFolder->property("folderPath").toString();
                    if (!folder.isEmpty())
                        DesktopIntegration::openFolder(folder);
                });
        resultHeader->addWidget(previousClip);
        resultHeader->addWidget(nextClip);
        resultHeader->addWidget(m_rosyOpenFolder);
        layout->addLayout(resultHeader);
        m_rosyResults = new QListWidget;
        m_rosyResults->setObjectName(QStringLiteral("rosyResults"));
        m_rosyResults->setSpacing(8);
        m_rosyResults->setVerticalScrollMode(QAbstractItemView::ScrollPerPixel);
        connect(m_rosyResults, &QListWidget::itemDoubleClicked, m_rosyDialog,
                [](QListWidgetItem* item)
                {
                    DesktopIntegration::playVideo(item->data(Qt::UserRole).toString());
                });
        connect(m_rosyResults, &QListWidget::currentRowChanged, this,
                &MainWindow::showRosyClipPreview);
        connect(previousClip, &QPushButton::clicked, m_rosyDialog,
                [this]
                {
                    if (m_rosyResults->count() == 0)
                        return;
                    const auto row = qMax(0, m_rosyResults->currentRow() - 1);
                    m_rosyResults->setCurrentRow(row);
                    m_rosyResults->scrollToItem(m_rosyResults->item(row));
                });
        connect(nextClip, &QPushButton::clicked, m_rosyDialog,
                [this]
                {
                    if (m_rosyResults->count() == 0)
                        return;
                    const auto row = qMin(m_rosyResults->count() - 1,
                                          m_rosyResults->currentRow() + 1);
                    m_rosyResults->setCurrentRow(row);
                    m_rosyResults->scrollToItem(m_rosyResults->item(row));
                });
        auto* resultBody = new QHBoxLayout;
        m_rosyEditedPreview = new QLabel(QStringLiteral("Edited preview\nwill appear here"));
        m_rosyEditedPreview->setObjectName(QStringLiteral("rosyEditedPreview"));
        m_rosyEditedPreview->setFixedSize(180, 320);
        m_rosyEditedPreview->setAlignment(Qt::AlignCenter);
        resultBody->addWidget(m_rosyEditedPreview, 0, Qt::AlignTop);
        resultBody->addWidget(m_rosyResults, 1);
        layout->addLayout(resultBody, 1);

        auto* close = new QPushButton(QStringLiteral("Send to background"));
        close->setObjectName(QStringLiteral("rosyResultAction"));
        connect(close, &QPushButton::clicked, this,
                &MainWindow::hideRosyStudioToBackground);
        layout->addWidget(close, 0, Qt::AlignRight);

        scroll->setWidget(content);
        shell->addWidget(scroll, 1);
    }
    updateRosyBackgroundIndicator(false);
    m_rosyDialog->showNormal();
    m_rosyDialog->raise();
    m_rosyDialog->activateWindow();
    m_rosySource->setFocus();
}

void MainWindow::hideRosyStudioToBackground()
{
    if (m_rosyDialog)
        m_rosyDialog->hide();
    updateRosyBackgroundIndicator(true);
}

void MainWindow::updateRosyBackgroundIndicator(bool inBackground)
{
    const auto working = !m_rosyRequestId.isEmpty();
    const auto tooltip = working
        ? QStringLiteral("Rosy is working in the background · Click to reopen")
        : QStringLiteral("Rosy is in the background · Click to reopen");
    if (m_rosyDockButton)
    {
        m_rosyDockButton->setVisible(inBackground);
        m_rosyDockButton->setToolTip(tooltip);
    }
    if (m_rosyTray)
    {
        m_rosyTray->setToolTip(tooltip);
        m_rosyTray->setVisible(inBackground);
    }
}

void MainWindow::requestRosyPreview()
{
    if (!m_rosySource || !m_rosyGenerate)
        return;
    if (!m_rosyRequestId.isEmpty())
        return;
    const auto source = m_rosySource->text().trimmed();
    if (source.isEmpty())
    {
        m_rosyThumbnail->setText(QStringLiteral("Paste a link"));
        m_rosyPreviewTitle->setText(QStringLiteral("No video linked yet"));
        m_rosyPreviewDetails->setText(
            QStringLiteral("The title, channel, duration, and thumbnail will appear here."));
        return;
    }
    if (QFileInfo::exists(source))
    {
        m_rosyThumbnail->setText(QStringLiteral("LOCAL"));
        m_rosyPreviewTitle->setText(QFileInfo(source).completeBaseName());
        m_rosyPreviewDetails->setText(QStringLiteral("Local video selected · Ready to clip"));
        m_rosyGenerate->setEnabled(m_rosyAvailable && m_brain->isConnected());
        return;
    }
    const QUrl url(source);
    const auto host = url.host().toLower();
    const auto youtube = host == QStringLiteral("youtu.be") ||
                         host == QStringLiteral("youtube.com") ||
                         host.endsWith(QStringLiteral(".youtube.com"));
    if (!youtube)
    {
        m_rosyThumbnail->setText(QStringLiteral("LINK"));
        m_rosyPreviewTitle->setText(QStringLiteral("Direct media link"));
        m_rosyPreviewDetails->setText(QStringLiteral("Ready to clip"));
        m_rosyGenerate->setEnabled(url.isValid() && m_rosyAvailable && m_brain->isConnected());
        return;
    }
    m_rosyPreviewRequestId = QUuid::createUuid().toString(QUuid::WithoutBraces);
    m_rosyThumbnail->setText(QStringLiteral("Loading…"));
    m_rosyPreviewTitle->setText(QStringLiteral("Linking YouTube video…"));
    m_rosyPreviewDetails->setText(QStringLiteral("Reading title and thumbnail"));
    m_brain->previewRosySource(source, m_conversationId, m_rosyPreviewRequestId);
}

void MainWindow::startRosyJob()
{
    if (!m_rosyRequestId.isEmpty())
        return;
    const auto source = m_rosySource->text().trimmed();
    if (source.isEmpty())
    {
        m_rosyStatus->setText(QStringLiteral("Choose a video or paste a YouTube link first."));
        return;
    }
    m_rosyRequestId = QUuid::createUuid().toString(QUuid::WithoutBraces);
    m_rosyGenerate->setEnabled(false);
    m_rosyResults->clear();
    if (m_rosyPreviewMovie)
    {
        m_rosyPreviewMovie->stop();
        m_rosyPreviewMovie->deleteLater();
        m_rosyPreviewMovie = nullptr;
    }
    m_rosyEditedPreview->setPixmap({});
    m_rosyEditedPreview->setText(QStringLiteral("Building edited preview…"));
    m_rosyOpenFolder->setEnabled(false);
    m_rosyOpenFolder->setProperty("folderPath", QString());
    m_rosyProgress->setValue(0);
    m_rosyStatus->setText(QStringLiteral("Rosy is importing and preparing the video…"));
    setPresentationState(PresentationState::Acting,
                         QStringLiteral("Rosy is preparing your clips"));
    const QJsonObject editing{
        {QStringLiteral("preset"), m_rosyPreset->currentText().toUpper()},
        {QStringLiteral("captionStyle"), m_rosyCaptionStyle->currentText()},
        {QStringLiteral("captionAnimation"), m_rosyCaptionAnimation->currentText()},
        {QStringLiteral("captionPosition"), m_rosyCaptionPosition->currentText()},
        {QStringLiteral("captionWordsPerGroup"), m_rosyCaptionWords->currentData().toInt()},
        {QStringLiteral("captionHighlightColor"), m_rosyCaptionHighlight->currentData().toString()},
        {QStringLiteral("smartReframe"), m_rosySmartReframe->isChecked()},
        {QStringLiteral("removeDeadAir"), m_rosyRemoveDeadAir->isChecked()},
        {QStringLiteral("fillerCleanup"), m_rosyFillerCleanup->currentText()},
        {QStringLiteral("zoomPreset"), m_rosyZoomPreset->currentText()},
        {QStringLiteral("keywordEmphasis"), m_rosyKeywordEmphasis->isChecked()},
        {QStringLiteral("framingMode"), m_rosyFramingMode->currentText()}};
    if (!m_brain->createRosyClips(source, m_rosyClipCount->value(),
                                  m_rosyClipSeconds->value(), m_rosyCaptions->isChecked(),
                                  m_rosySemanticRanking->isChecked(), editing, selectedBrainMode(),
                                  m_conversationId,
                                  m_rosyRequestId))
    {
        m_rosyRequestId.clear();
        m_rosyGenerate->setEnabled(true);
        m_rosyStatus->setText(QStringLiteral("Ella could not start the Rosy job."));
    }
    else if (!m_rosyDialog->isVisible())
    {
        updateRosyBackgroundIndicator(true);
    }
}

void MainWindow::handleRosyEvent(
    const QString& type, const QJsonObject& payload, const QString& conversationId)
{
    if (!m_rosyDialog)
        return;
    if (type == QStringLiteral("rosy.job.started"))
    {
        m_rosyProgress->setValue(2);
        m_rosyStatus->setText(QStringLiteral("Rosy is importing and inspecting the source video…"));
        if (!m_rosyDialog->isVisible())
            updateRosyBackgroundIndicator(true);
    }
    else if (type == QStringLiteral("rosy.job.progress"))
    {
        const auto completed = payload.value("completed").toInt();
        const auto total = qMax(1, payload.value("total").toInt());
        m_rosyProgress->setValue(qBound(2, completed * 100 / total, 99));
        m_rosyProgress->setFormat(QStringLiteral("%p%"));
        m_rosyStatus->setText(payload.value("status").toString());
        if (!m_rosyDialog->isVisible())
            updateRosyBackgroundIndicator(true);
    }
    else if (type == QStringLiteral("rosy.job.completed"))
    {
        m_rosyProgress->setValue(100);
        const auto outputDirectory = payload.value("outputDirectory").toString();
        const auto semanticRanked = payload.value("semanticRanked").toBool();
        const auto clips = payload.value("clips").toArray();
        for (const auto& clipValue : clips)
        {
            const auto clip = clipValue.toObject();
            const auto path = clip.value("path").toString();
            auto* item = new QListWidgetItem(m_rosyResults);
            item->setData(Qt::UserRole, path);
            item->setData(Qt::UserRole + 1, clip.value("previewPath").toString());
            item->setData(Qt::UserRole + 2, clip.value("thumbnailPath").toString());
            const auto debug = clip.value("debug").toObject();
            item->setData(Qt::UserRole + 3, debug);
            const auto debugEnabled =
                QSettings().value(QStringLiteral("developer/rosyEditingDebug"), false).toBool();
            item->setSizeHint(QSize(0, debugEnabled ? 214 : 150));

            auto* card = new QWidget(m_rosyResults);
            card->setObjectName(QStringLiteral("rosyClipCard"));
            auto* cardLayout = new QHBoxLayout(card);
            cardLayout->setContentsMargins(10, 9, 10, 9);
            cardLayout->setSpacing(12);
            auto* thumbnail = new QLabel;
            thumbnail->setObjectName(QStringLiteral("rosyClipThumbnail"));
            thumbnail->setFixedSize(74, 132);
            thumbnail->setAlignment(Qt::AlignCenter);
            const QPixmap preview(clip.value("thumbnailPath").toString());
            if (!preview.isNull())
                thumbnail->setPixmap(preview.scaled(
                    thumbnail->size(), Qt::KeepAspectRatio, Qt::SmoothTransformation));
            else
                thumbnail->setText(QStringLiteral("CLIP %1").arg(clip.value("index").toInt()));
            cardLayout->addWidget(thumbnail);

            auto* details = new QVBoxLayout;
            auto* clipTitle = new QLabel(
                QStringLiteral("Clip %1").arg(clip.value("index").toInt()));
            clipTitle->setObjectName(QStringLiteral("rosyClipTitle"));
            auto* metadata = new QLabel(
                QStringLiteral("%1 sec  ·  starts %2s  ·  score %3/100%4")
                    .arg(clip.value("durationSeconds").toDouble(), 0, 'f', 0)
                    .arg(clip.value("startSeconds").toDouble(), 0, 'f', 1)
                    .arg(clip.value("score").toInt())
                    .arg(clip.value("captions").toBool()
                             ? QStringLiteral("  ·  CAPTIONED") : QStringLiteral("  ·  NO CAPTIONS")));
            metadata->setObjectName(QStringLiteral("rosyClipMeta"));
            auto* reason = new QLabel(clip.value("selectionReason").toString());
            reason->setObjectName(QStringLiteral("rosyClipReason"));
            reason->setWordWrap(true);
            details->addWidget(clipTitle);
            details->addWidget(metadata);
            details->addWidget(reason);
            if (debugEnabled)
            {
                auto* debugLabel = new QLabel(
                    QStringLiteral("Original %1s → %2s  ·  Final %3s  ·  Removed %4s\n"
                                   "Framing: %5  ·  Tracking: %6  ·  Words %7  ·  Events %8  ·  Zooms %9  ·  Cuts %10  ·  Hook %11s  ·  %12")
                        .arg(debug.value("originalStartSeconds").toDouble(), 0, 'f', 1)
                        .arg(debug.value("originalEndSeconds").toDouble(), 0, 'f', 1)
                        .arg(debug.value("finalDurationSeconds").toDouble(), 0, 'f', 1)
                        .arg(debug.value("removedSilenceSeconds").toDouble(), 0, 'f', 1)
                        .arg(debug.value("framingMode").toString())
                        .arg(debug.value("trackingMode").toString())
                        .arg(debug.value("captionWords").toInt())
                        .arg(debug.value("captionEvents").toInt())
                        .arg(debug.value("zoomEvents").toInt())
                        .arg(debug.value("cuts").toInt())
                        .arg(debug.value("hookAdjustmentSeconds").toDouble(), 0, 'f', 1)
                        .arg(debug.value("renderer").toString()));
                debugLabel->setObjectName(QStringLiteral("rosyClipMeta"));
                debugLabel->setWordWrap(true);
                details->addWidget(debugLabel);
            }
            details->addStretch();
            auto* actions = new QHBoxLayout;
            auto* play = new QPushButton(QStringLiteral("▶  Play clip"));
            play->setObjectName(QStringLiteral("rosyPlayClip"));
            auto* showFile = new QPushButton(QStringLiteral("Show file"));
            showFile->setObjectName(QStringLiteral("rosyResultAction"));
            connect(play, &QPushButton::clicked, card,
                    [path] { DesktopIntegration::playVideo(path); });
            connect(showFile, &QPushButton::clicked, card,
                    [path] { DesktopIntegration::showFile(path); });
            actions->addWidget(play);
            actions->addWidget(showFile);
            actions->addStretch();
            details->addLayout(actions);
            cardLayout->addLayout(details, 1);
            m_rosyResults->setItemWidget(item, card);
        }
        if (!clips.isEmpty())
            m_rosyResults->setCurrentRow(0);
        m_rosyOpenFolder->setProperty("folderPath", outputDirectory);
        m_rosyOpenFolder->setEnabled(!outputDirectory.isEmpty());
        if (conversationId == m_conversationId)
        {
            m_conversation->appendRosyBatch(
                QStringLiteral("Rosy generated clips"), outputDirectory, clips);
        }
        m_rosyStatus->setText(
            QStringLiteral("Finished %1 clip(s)%2. Saved in %3")
                .arg(clips.size())
                .arg(semanticRanked ? QStringLiteral(" · ranked by Ella") : QString())
                .arg(outputDirectory));
        m_rosyGenerate->setEnabled(true);
        m_rosyRequestId.clear();
        if (!m_rosyDialog->isVisible())
        {
            updateRosyBackgroundIndicator(true);
            if (m_rosyTray)
            {
                m_rosyTray->showMessage(
                    QStringLiteral("Rosy finished"),
                    QStringLiteral("%1 clip(s) are ready. Click the rose to view them.")
                        .arg(clips.size()),
                    QSystemTrayIcon::Information, 5000);
            }
        }
        setPresentationState(PresentationState::Idle,
                             QStringLiteral("Rosy finished your clips"));
    }
}

void MainWindow::showRosyClipPreview(int row)
{
    if (!m_rosyEditedPreview || !m_rosyResults || row < 0 || row >= m_rosyResults->count())
        return;
    if (m_rosyPreviewMovie)
    {
        m_rosyPreviewMovie->stop();
        m_rosyPreviewMovie->deleteLater();
        m_rosyPreviewMovie = nullptr;
    }
    const auto* item = m_rosyResults->item(row);
    const auto previewPath = item->data(Qt::UserRole + 1).toString();
    if (!previewPath.isEmpty() && QFileInfo::exists(previewPath))
    {
        m_rosyPreviewMovie = new QMovie(previewPath, QByteArray(), m_rosyEditedPreview);
        m_rosyPreviewMovie->setScaledSize(m_rosyEditedPreview->size());
        m_rosyEditedPreview->setMovie(m_rosyPreviewMovie);
        m_rosyPreviewMovie->start();
        return;
    }
    const QPixmap thumbnail(item->data(Qt::UserRole + 2).toString());
    if (!thumbnail.isNull())
    {
        m_rosyEditedPreview->setPixmap(thumbnail.scaled(
            m_rosyEditedPreview->size(), Qt::KeepAspectRatio, Qt::SmoothTransformation));
        return;
    }
    m_rosyEditedPreview->setPixmap({});
    m_rosyEditedPreview->setText(QStringLiteral("Preview unavailable\nDouble-click to open clip"));
}

void MainWindow::showDeveloperPanel()
{
    if (!m_developerPanel)
    {
        m_developerPanel = new QDialog(this);
        m_developerPanel->setObjectName(QStringLiteral("developerPanel"));
        m_developerPanel->setWindowTitle(QStringLiteral("Ella Developer Diagnostics"));
        m_developerPanel->resize(820, 650);
        auto* layout = new QVBoxLayout(m_developerPanel);
        layout->setContentsMargins(22, 20, 22, 20);
        auto* title = new QLabel(QStringLiteral("Developer diagnostics"));
        title->setObjectName(QStringLiteral("libraryTitle"));
        auto* note = new QLabel(QStringLiteral(
            "Live implementation details are isolated here so the main experience stays calm."));
        note->setObjectName(QStringLiteral("mutedText"));
        layout->addWidget(title);
        layout->addWidget(note);
        m_naturalnessDebugCheck = new QCheckBox(QStringLiteral("Naturalness Debug"));
        m_naturalnessDebugCheck->setChecked(
            QSettings().value(QStringLiteral("developer/naturalnessDebug"), false).toBool());
        m_naturalnessDebugCheck->setToolTip(QStringLiteral(
            "Show Ella’s per-response tone, length, repetition, narration, and question metrics."));
        layout->addWidget(m_naturalnessDebugCheck);
        m_naturalnessMetrics = new QLabel(naturalnessSummary(m_lastNaturalnessMetrics));
        m_naturalnessMetrics->setObjectName(QStringLiteral("activityDetail"));
        m_naturalnessMetrics->setWordWrap(true);
        m_naturalnessMetrics->setVisible(m_naturalnessDebugCheck->isChecked());
        layout->addWidget(m_naturalnessMetrics);
        connect(m_naturalnessDebugCheck, &QCheckBox::toggled, m_developerPanel,
                [this](bool enabled)
                {
                    QSettings().setValue(QStringLiteral("developer/naturalnessDebug"), enabled);
                    if (m_naturalnessMetrics)
                        m_naturalnessMetrics->setVisible(enabled);
                });
        auto* grid = new QGridLayout;
        const QStringList names{QStringLiteral("Presentation state"),
                                QStringLiteral("Laya classification"),
                                QStringLiteral("Selected route"),
                                QStringLiteral("Tool calls"),
                                QStringLiteral("Voice pipeline"),
                                QStringLiteral("Backend connection"),
                                QStringLiteral("Local model"),
                                QStringLiteral("System usage")};
        const QStringList values{presentationStateName(m_presentationState),
                                 QStringLiteral("Not reported by the current backend"),
                                 selectedBrainMode(),
                                 QStringLiteral("Structured tool events appear below"),
                                 m_voiceTelemetry->text(),
                                 m_brain->isConnected() ? QStringLiteral("Authenticated Unix socket")
                                                        : QStringLiteral("Disconnected"),
                                 m_modelLabel->text(),
                                 QStringLiteral("Sampling…")};
        for (int i = 0; i < names.size(); ++i)
        {
            auto* key = new QLabel(names[i]);
            key->setObjectName(QStringLiteral("drawerSection"));
            auto* value = new QLabel(values[i]);
            value->setObjectName(QStringLiteral("activityDetail"));
            value->setWordWrap(true);
            grid->addWidget(key, i, 0, Qt::AlignTop);
            grid->addWidget(value, i, 1);
            if (i == 7)
                m_systemUsageLabel = value;
        }
        grid->setColumnStretch(1, 1);
        layout->addLayout(grid);
        auto* logTitle = new QLabel(QStringLiteral("RAW EVENT / ACTIVITY LOG"));
        logTitle->setObjectName(QStringLiteral("drawerSection"));
        layout->addWidget(logTitle);
        m_diagnosticLog = new QTextBrowser;
        m_diagnosticLog->setObjectName(QStringLiteral("diagnosticLog"));
        m_diagnosticLog->document()->setMaximumBlockCount(500);
        m_diagnosticLog->setPlaceholderText(QStringLiteral("No diagnostic events yet."));
        for (const auto& entry : std::as_const(m_diagnosticEntries))
            m_diagnosticLog->append(entry);
        layout->addWidget(m_diagnosticLog, 1);
        auto* close = new QPushButton(QStringLiteral("Close"));
        connect(close, &QPushButton::clicked, m_developerPanel, &QDialog::hide);
        layout->addWidget(close, 0, Qt::AlignRight);

        m_cpuSampleTicks = processCpuTicks();
        m_cpuSampleMs = QDateTime::currentMSecsSinceEpoch();
        m_systemUsageLabel->setText(
            QStringLiteral("CPU sampling…  •  Memory %1  •  GPU %2")
                .arg(processMemoryUsage(), gpuUsage()));
        auto* metrics = new QTimer(m_developerPanel);
        metrics->setInterval(2000);
        connect(metrics, &QTimer::timeout, m_developerPanel,
                [this]
                {
                    const auto nowTicks = processCpuTicks();
                    const auto nowMs = QDateTime::currentMSecsSinceEpoch();
                    const auto elapsedSeconds = static_cast<double>(nowMs - m_cpuSampleMs) / 1000.0;
                    const auto hz = static_cast<double>(::sysconf(_SC_CLK_TCK));
                    const auto cpu = elapsedSeconds > 0.0 && hz > 0.0
                                         ? static_cast<double>(nowTicks - m_cpuSampleTicks) / hz /
                                               elapsedSeconds * 100.0
                                         : 0.0;
                    m_cpuSampleTicks = nowTicks;
                    m_cpuSampleMs = nowMs;
                    if (m_systemUsageLabel)
                        m_systemUsageLabel->setText(
                            QStringLiteral("CPU %1%  •  Memory %2  •  GPU %3")
                                .arg(cpu, 0, 'f', 1)
                                .arg(processMemoryUsage(), gpuUsage()));
                });
        metrics->start();
    }
    m_developerPanel->show();
    m_developerPanel->raise();
    m_developerPanel->activateWindow();
}

void MainWindow::appendDiagnostic(const QString& text)
{
    const auto entry = QStringLiteral("%1  %2")
                           .arg(QDateTime::currentDateTime().toString(QStringLiteral("HH:mm:ss")),
                                text.toHtmlEscaped());
    m_diagnosticEntries.append(entry);
    while (m_diagnosticEntries.size() > 500)
        m_diagnosticEntries.removeFirst();
    if (m_diagnosticLog)
        m_diagnosticLog->append(entry);
}

void MainWindow::startNewConversation()
{
    if (!m_activeMessageId.isEmpty() || m_voiceCapturing)
        return;
    m_conversationId = QUuid::createUuid().toString(QUuid::WithoutBraces);
    m_conversation->clear();
    m_localOnlyCheck->setEnabled(true);
    m_localOnlyCheck->setChecked(isLocalMode(selectedBrainMode()));
    m_modeCombo->setEnabled(true);
    setConversationActive(false);
    setPresentationState(m_brain->isConnected() ? PresentationState::Idle
                                                : PresentationState::Offline,
                         QStringLiteral("Ready for a new conversation"));
    m_input->setFocus();
}

void MainWindow::refreshLibrary(const QJsonObject& payload)
{
    m_conversationSummaries = payload.value("conversations").toArray();
    m_workspaceSummaries = payload.value("workspaces").toArray();
    if (m_workspaceList)
    {
        const auto selectedId = m_workspaceId;
        m_workspaceList->clear();
        auto* all = new QListWidgetItem(QStringLiteral("◫  All conversations"), m_workspaceList);
        all->setData(Qt::UserRole, QString());
        all->setData(Qt::UserRole + 1, QString());
        for (const auto& value : m_workspaceSummaries)
        {
            const auto workspace = value.toObject();
            auto* item = new QListWidgetItem(
                QStringLiteral("▸  %1").arg(workspace.value("name").toString()), m_workspaceList);
            item->setData(Qt::UserRole, workspace.value("id").toString());
            item->setData(Qt::UserRole + 1, workspace.value("path").toString());
            item->setToolTip(workspace.value("path").toString());
        }
        for (int i = 0; i < m_workspaceList->count(); ++i)
        {
            if (m_workspaceList->item(i)->data(Qt::UserRole).toString() == selectedId)
            {
                m_workspaceList->setCurrentRow(i);
                break;
            }
        }
        if (m_workspaceList->currentRow() < 0)
            m_workspaceList->setCurrentRow(0);
    }
    refreshConversationList();
}

void MainWindow::refreshConversationList()
{
    if (!m_conversationList)
        return;
    const auto query = m_conversationSearch ? m_conversationSearch->text().trimmed() : QString();
    m_conversationList->clear();
    for (const auto& value : m_conversationSummaries)
    {
        const auto conversation = value.toObject();
        const auto title = conversation.value("title").toString(QStringLiteral("New conversation"));
        if (!m_workspaceId.isEmpty() &&
            conversation.value("workspaceId").toString() != m_workspaceId)
            continue;
        if (!query.isEmpty() && !title.contains(query, Qt::CaseInsensitive))
            continue;
        const auto updated = QDateTime::fromMSecsSinceEpoch(
            conversation.value("updatedAtMs").toInteger()).toLocalTime();
        auto* item = new QListWidgetItem(
            QStringLiteral("%1\n%2").arg(title, updated.toString(QStringLiteral("MMM d · h:mm AP"))),
            m_conversationList);
        item->setData(Qt::UserRole, conversation.value("id").toString());
        item->setData(Qt::UserRole + 1, conversation.value("workspaceId").toString());
        item->setData(Qt::UserRole + 2, title);
        item->setToolTip(conversation.value("localOnly").toBool()
                             ? QStringLiteral("Local-only conversation")
                             : conversation.value("mode").toString());
        if (conversation.value("id").toString() == m_conversationId)
            m_conversationList->setCurrentItem(item);
    }
    if (m_conversationList->count() == 0)
    {
        auto* empty = new QListWidgetItem(
            !query.isEmpty() ? QStringLiteral("No matching conversations")
            : m_workspaceId.isEmpty() ? QStringLiteral("No conversations yet")
                                    : QStringLiteral("No conversations in this workspace"),
            m_conversationList);
        empty->setFlags(Qt::NoItemFlags);
    }
}

void MainWindow::openConversation(const QString& conversationId)
{
    if (conversationId.isEmpty() || !m_activeMessageId.isEmpty() || m_voiceCapturing)
        return;
    m_brain->openConversation(conversationId);
}

void MainWindow::showSkills()
{
    if (!m_skillsDialog)
    {
        m_skillsDialog = new QDialog(this);
        m_skillsDialog->setObjectName(QStringLiteral("skillsDialog"));
        m_skillsDialog->setWindowTitle(QStringLiteral("Ella Skills"));
        m_skillsDialog->resize(620, 520);
        auto* layout = new QVBoxLayout(m_skillsDialog);
        auto* intro = new QLabel(QStringLiteral(
            "Skills are the actions Ella can use inside your selected workspace."));
        intro->setObjectName(QStringLiteral("mutedText"));
        intro->setWordWrap(true);
        layout->addWidget(intro);
        m_skillsList = new QListWidget;
        m_skillsList->setObjectName(QStringLiteral("skillsList"));
        layout->addWidget(m_skillsList, 1);
        auto* close = new QPushButton(QStringLiteral("Close"));
        connect(close, &QPushButton::clicked, m_skillsDialog, &QDialog::close);
        layout->addWidget(close, 0, Qt::AlignRight);
    }
    m_skillsList->clear();
    m_skillsList->addItem(QStringLiteral("Loading Ella’s skills…"));
    m_brain->requestSkills();
    m_skillsDialog->show();
    m_skillsDialog->raise();
    m_skillsDialog->activateWindow();
}

void MainWindow::showMemory()
{
    if (!m_memoryDialog)
    {
        m_memoryDialog = new QDialog(this);
        m_memoryDialog->setObjectName(QStringLiteral("memoryDialog"));
        m_memoryDialog->setWindowTitle(QStringLiteral("Ella Memory"));
        m_memoryDialog->resize(640, 520);
        auto* layout = new QVBoxLayout(m_memoryDialog);
        auto* intro = new QLabel(QStringLiteral(
            "Saved memories stay here until you remove them. Workspace memories show their folder on hover."));
        intro->setObjectName(QStringLiteral("mutedText"));
        intro->setWordWrap(true);
        layout->addWidget(intro);
        m_memoryList = new QListWidget;
        m_memoryList->setObjectName(QStringLiteral("memoryList"));
        layout->addWidget(m_memoryList, 1);
        auto* actions = new QHBoxLayout;
        auto* add = new QPushButton(QStringLiteral("＋ Add memory"));
        connect(add, &QPushButton::clicked, this,
                [this]
                {
                    bool ok = false;
                    const auto content = QInputDialog::getMultiLineText(
                        this, QStringLiteral("Add memory"),
                        QStringLiteral("What should Ella remember?"), {}, &ok);
                    if (ok && !content.trimmed().isEmpty())
                        m_brain->addMemory(content, m_workspacePath,
                                           isLocalMode(selectedBrainMode()));
                });
        auto* remove = new QPushButton(QStringLiteral("Delete selected"));
        connect(remove, &QPushButton::clicked, this,
                [this]
                {
                    auto* item = m_memoryList->currentItem();
                    if (item)
                        m_brain->deleteMemory(item->data(Qt::UserRole).toLongLong());
                });
        auto* close = new QPushButton(QStringLiteral("Close"));
        connect(close, &QPushButton::clicked, m_memoryDialog, &QDialog::close);
        actions->addWidget(add);
        actions->addWidget(remove);
        actions->addStretch();
        actions->addWidget(close);
        layout->addLayout(actions);
    }
    m_memoryList->clear();
    m_memoryList->addItem(QStringLiteral("Loading memories…"));
    m_brain->requestMemories();
    m_memoryDialog->show();
    m_memoryDialog->raise();
    m_memoryDialog->activateWindow();
}

void MainWindow::stopGeneration()
{
    if (m_activeMessageId.isEmpty())
        return;
    appendDiagnostic(QStringLiteral("Generation stopped by user; restarting the owned brain process."));
    m_activeMessageId.clear();
    m_currentResponseText.clear();
    m_stopButton->hide();
    m_sendButton->show();
    m_brain->restart();
    setPresentationState(PresentationState::Offline, QStringLiteral("Stopping response…"));
}

void MainWindow::resizeEvent(QResizeEvent* event)
{
    QMainWindow::resizeEvent(event);
    if (m_ellaCore)
        m_ellaCore->setDisplayExtent(event->size().height() - 350);
    if (event->size().width() < 1180)
    {
        if (m_leftDrawer)
            m_leftDrawer->setOpen(false);
        if (m_rightDrawer)
            m_rightDrawer->setOpen(false);
    }
}

bool MainWindow::eventFilter(QObject* watched, QEvent* event)
{
    if (watched == m_input && m_composer &&
        (event->type() == QEvent::FocusIn || event->type() == QEvent::FocusOut))
    {
        m_composer->setProperty("focused", event->type() == QEvent::FocusIn);
        m_composer->style()->unpolish(m_composer);
        m_composer->style()->polish(m_composer);
    }
    if (watched == m_rosyDialog)
    {
        if (event->type() == QEvent::Show)
        {
            updateRosyBackgroundIndicator(false);
        }
        else if (event->type() == QEvent::Hide && !QApplication::closingDown())
        {
            updateRosyBackgroundIndicator(true);
        }
        else if (event->type() == QEvent::WindowStateChange &&
                 m_rosyDialog->isMinimized())
        {
            QTimer::singleShot(0, this, &MainWindow::hideRosyStudioToBackground);
        }
    }
    return QMainWindow::eventFilter(watched, event);
}

void MainWindow::configurePreviewCapture()
{
    // Preview states are applied only inside the existing headless smoke-test path.
}

QString MainWindow::selectedBrainMode() const
{
    if (!m_modeCombo)
        return QStringLiteral("SOL");
    const auto value = m_modeCombo->currentData().toString();
    return value.isEmpty() ? m_modeCombo->currentText() : value;
}

int MainWindow::findBrainMode(const QString& mode) const
{
    if (!m_modeCombo)
        return -1;
    const auto dataIndex = m_modeCombo->findData(mode);
    return dataIndex >= 0 ? dataIndex : m_modeCombo->findText(mode);
}

void MainWindow::configureTray(bool enableTray)
{
    if (!enableTray || !QSystemTrayIcon::isSystemTrayAvailable())
    {
        return;
    }
    m_tray = new QSystemTrayIcon(style()->standardIcon(QStyle::SP_ComputerIcon), this);
    m_tray->setToolTip(QStringLiteral("Ella — Native AI Assistant"));
    auto* menu = new QMenu(this);
    auto* showAction = menu->addAction(QStringLiteral("Show Ella"));
    auto* quitAction = menu->addAction(QStringLiteral("Quit"));
    connect(showAction, &QAction::triggered, this,
            [this]
            {
                showNormal();
                raise();
                activateWindow();
            });
    connect(quitAction, &QAction::triggered, qApp, &QApplication::quit);
    connect(m_tray, &QSystemTrayIcon::activated, this,
            [this](QSystemTrayIcon::ActivationReason reason)
            {
                if (reason == QSystemTrayIcon::Trigger)
                {
                    isVisible() ? hide() : show();
                }
            });
    m_tray->setContextMenu(menu);
    m_tray->show();

    m_rosyTray = new QSystemTrayIcon(rosyIcon(), this);
    m_rosyTray->setToolTip(QStringLiteral("Rosy clip studio"));
    auto* rosyMenu = new QMenu(this);
    auto* showRosyAction = rosyMenu->addAction(QStringLiteral("Open Rosy"));
    auto* showEllaAction = rosyMenu->addAction(QStringLiteral("Show Ella"));
    connect(showRosyAction, &QAction::triggered, this, &MainWindow::showRosyStudio);
    connect(showEllaAction, &QAction::triggered, this,
            [this]
            {
                showNormal();
                raise();
                activateWindow();
            });
    connect(m_rosyTray, &QSystemTrayIcon::activated, this,
            [this](QSystemTrayIcon::ActivationReason reason)
            {
                if (reason == QSystemTrayIcon::Trigger ||
                    reason == QSystemTrayIcon::DoubleClick)
                {
                    showRosyStudio();
                }
            });
    m_rosyTray->setContextMenu(rosyMenu);
    m_rosyTray->hide();
}

void MainWindow::submitMessage()
{
    const auto text = m_input->toPlainText().trimmed();
    if (text.isEmpty() || !m_brain->isConnected() || !m_activeMessageId.isEmpty())
    {
        return;
    }

    m_activeMessageId = QUuid::createUuid().toString(QUuid::WithoutBraces);
    m_currentResponseText.clear();
    traceUi(QStringLiteral("mainwindow.submit"),
            QStringLiteral("prompt=%1 mode=%2 messageId=%3")
                .arg(text, selectedBrainMode(), m_activeMessageId));
    setConversationActive(true);
    setPresentationState(PresentationState::Routing,
                         QStringLiteral("Ella is choosing the right model route"));
    appendSpeaker(QStringLiteral("You"), EllaDesign::Color::Lavender);
    appendDelta(text);
    if (!m_brain->sendChat(text, selectedBrainMode(),
                           m_profileCombo->currentData().toString(), m_localOnlyCheck->isChecked(),
                           m_adultRoleplayEnabled, m_conversationId, m_activeMessageId,
                           m_workspaceId))
    {
        m_toolActivity->setText(QStringLiteral("Could not write request to brain socket."));
        m_activeMessageId.clear();
        setPresentationState(PresentationState::Error,
                             QStringLiteral("Ella could not send the request"));
        return;
    }
    m_input->clear();
    m_sendButton->setEnabled(false);
    m_sendButton->hide();
    m_stopButton->show();
}

void MainWindow::handleProtocolEvent(const QJsonObject& event)
{
    const auto type = event.value("type").toString();
    const auto payload = event.value("payload").toObject();
    traceUi(QStringLiteral("mainwindow.event"),
            QStringLiteral("type=%1 messageId=%2").arg(type, event.value("messageId").toString()));
    appendDiagnostic(QStringLiteral("IPC event: %1").arg(type));
    if (type == QStringLiteral("hello.ack"))
    {
        const auto routing = payload.value("routing").toObject();
        const auto backend = routing.value("sol").toString(QStringLiteral("unavailable"));
        m_reviewAvailable =
            !routing.value("solWithAstra").isNull() && !routing.value("solWithAstra").isUndefined();
        m_localAvailable =
            !routing.value("local").isNull() && !routing.value("local").isUndefined();
        const auto voice = payload.value("voice").toObject();
        const auto tts = payload.value("tts").toObject();
        const auto rosy = payload.value("rosy").toObject();
        m_rosyAvailable = rosy.value("available").toBool();
        m_rosyCaptionsAvailable = rosy.value("captionsAvailable").toBool();
        m_rosyYouTubeAvailable = rosy.value("youtubeAvailable").toBool();
        const auto rosyWhisperAvailable = rosy.value("whisperAvailable").toBool();
        const auto rosyWhisperModel = rosy.value("whisperModel").toString();
        if (m_rosyCaptions)
        {
            m_rosyCaptions->setEnabled(m_rosyCaptionsAvailable);
            m_rosyCaptions->setChecked(m_rosyCaptionsAvailable);
            m_rosyCaptions->setToolTip(
                m_rosyCaptionsAvailable
                    ? QStringLiteral("Uses YouTube timed captions when available, then falls back "
                                     "to Ella’s configured local Whisper model")
                    : QStringLiteral("Configure whisper.cpp and a model in Ella Settings"));
        }
        if (m_rosyCaptionStyle)
        {
            m_rosyCaptionStyle->setEnabled(m_rosyCaptionsAvailable);
            if (!m_rosyCaptionsAvailable)
                m_rosyCaptionStyle->setCurrentText(QStringLiteral("Off"));
        }
        if (m_rosySemanticRanking)
        {
            m_rosySemanticRanking->setEnabled(m_rosyCaptionsAvailable);
            m_rosySemanticRanking->setChecked(m_rosyCaptionsAvailable);
        }
        if (m_rosyGenerate)
            requestRosyPreview();
        if (m_rosyStatus)
            m_rosyStatus->setText(
                m_rosyAvailable
                    ? QStringLiteral("Rosy is ready · %1 · %2 · outputs save to %3")
                          .arg(rosyWhisperAvailable
                                   ? QStringLiteral("Whisper %1 ready").arg(rosyWhisperModel)
                                   : m_rosyCaptionsAvailable
                                       ? QStringLiteral("YouTube captions ready")
                                       : QStringLiteral("captions need Whisper"),
                               m_rosyYouTubeAvailable ? QStringLiteral("YouTube ready")
                                                     : QStringLiteral("YouTube importer missing"),
                               rosy.value("outputRoot").toString())
                    : QStringLiteral("Rosy needs ffmpeg and ffprobe"));
        m_ttsAvailable = tts.value("available").toBool();
        const auto profiles = payload.value("profiles").toArray();
        auto selectedProfile =
            QSettings().value(QStringLiteral("brain/selectedProfile"),
                              m_profileCombo->currentData().toString())
                .toString();
        const QSignalBlocker profileSignals(m_profileCombo);
        m_profileCombo->clear();
        for (const auto& profileValue : profiles)
        {
            const auto profile = profileValue.toObject();
            m_profileCombo->addItem(profile.value("name").toString(),
                                    profile.value("id").toString());
            m_profileCombo->setItemData(m_profileCombo->count() - 1,
                                        profile.value("preferredBrain").toString(),
                                        Qt::UserRole + 1);
        }
        if (selectedBrainMode() == AdultRoleplayMode &&
            m_profileCombo->findData(QStringLiteral("companion")) >= 0)
            selectedProfile = QStringLiteral("companion");
        auto selectedIndex = m_profileCombo->findData(selectedProfile);
        if (selectedIndex < 0)
        {
            selectedIndex = m_profileCombo->findData(QStringLiteral("default"));
        }
        m_profileCombo->setCurrentIndex(qMax(0, selectedIndex));
        m_brain->requestLibrary();
        m_voiceAvailable = voice.value("available").toBool();
        m_micButton->setEnabled(m_voiceAvailable);
        m_micButton->setToolTip(
            m_voiceAvailable ? QStringLiteral("Push to talk")
                             : QStringLiteral("Configure whisper.cpp and a model in Settings"));
        m_voiceTelemetry->setText(
            m_voiceAvailable ? QStringLiteral("MICROPHONE  ●  READY\n"
                                              "TRANSCRIPTION  LOCAL / WHISPER.CPP\n"
                                              "TTS  %1")
                                   .arg(m_ttsAvailable ? QStringLiteral("● READY")
                                                       : QStringLiteral("○ NOT CONFIGURED"))
                             : QStringLiteral("MICROPHONE  ○  UNAVAILABLE\n"
                                              "TRANSCRIPTION  CONFIGURE IN SETTINGS\n"
                                              "TTS  %1")
                                   .arg(m_ttsAvailable ? QStringLiteral("● READY")
                                                       : QStringLiteral("○ NOT CONFIGURED")));
        setPresentationState(PresentationState::Idle,
                             QStringLiteral("Ella is ready for your next thought"));
        m_runtimeTelemetry->setText(QStringLiteral("UI       C++23 / Qt 6\n"
                                                   "BRAIN    C# / .NET 10\n"
                                                   "CHANNEL  UNIX / NDJSON\n"
                                                   "BACKEND  %1")
                                        .arg(backend));
        updateModePresentation();
        if (m_smokeMode)
        {
            const auto preview = qEnvironmentVariable("ELLA_UI_PREVIEW_STATE").toLower();
            if (!preview.isEmpty())
            {
                PresentationState state = PresentationState::Idle;
                if (preview == QStringLiteral("listening"))
                    state = PresentationState::Listening;
                else if (preview == QStringLiteral("thinking"))
                    state = PresentationState::Thinking;
                else if (preview == QStringLiteral("working"))
                    state = PresentationState::Acting;
                else if (preview == QStringLiteral("speaking"))
                    state = PresentationState::Speaking;
                else if (preview == QStringLiteral("error"))
                    state = PresentationState::Error;
                setPresentationState(state, QStringLiteral("Ella is %1")
                                                .arg(presentationStateName(state).toLower()));
                if (preview == QStringLiteral("developer"))
                    showDeveloperPanel();
                else if (preview == QStringLiteral("rosy"))
                    showRosyStudio();
                else if (preview == QStringLiteral("sidebar"))
                    toggleLeftDrawer();
                else if (preview == QStringLiteral("memory"))
                    showMemory();
                else if (preview == QStringLiteral("skills"))
                    showSkills();
                m_smokeStreamStarted = true;
                m_smokeReceivedDelta = true;
                m_smokeFinished = true;
                QTimer::singleShot(preview == QStringLiteral("developer") ||
                                           preview == QStringLiteral("rosy") ||
                                           preview == QStringLiteral("memory") ||
                                           preview == QStringLiteral("skills") ||
                                           preview == QStringLiteral("sidebar")
                                       ? 2300
                                       : 450,
                                   this,
                                   [this]
                                   {
                                       const auto screenshot =
                                           qEnvironmentVariable("ELLA_SMOKE_SCREENSHOT");
                                       if (!screenshot.isEmpty())
                                       {
                                           if (m_developerPanel && m_developerPanel->isVisible())
                                               m_developerPanel->grab().save(screenshot);
                                           else if (m_rosyDialog && m_rosyDialog->isVisible())
                                               m_rosyDialog->grab().save(screenshot);
                                           else if (m_memoryDialog && m_memoryDialog->isVisible())
                                               m_memoryDialog->grab().save(screenshot);
                                           else if (m_skillsDialog && m_skillsDialog->isVisible())
                                               m_skillsDialog->grab().save(screenshot);
                                           else
                                               grab().save(screenshot);
                                       }
                                       QApplication::quit();
                                   });
                return;
            }
            const auto smokeMode = qEnvironmentVariable("ELLA_SMOKE_MODE");
            if (!smokeMode.isEmpty() && findBrainMode(smokeMode) >= 0)
            {
                m_modeCombo->setCurrentIndex(findBrainMode(smokeMode));
                m_localOnlyCheck->setChecked(isLocalMode(smokeMode));
            }
            const auto promptList = qEnvironmentVariable("ELLA_SMOKE_PROMPTS");
            m_smokePrompts =
                promptList.isEmpty()
                    ? QStringList{qEnvironmentVariable("ELLA_SMOKE_PROMPT",
                                                       "Reply with exactly: ELLA_STREAMING_OK")}
                    : promptList.split(QStringLiteral("||"), Qt::SkipEmptyParts);
            m_input->setPlainText(m_smokePrompts.takeFirst());
            submitMessage();
        }
    }
    else if (type.startsWith(QStringLiteral("rosy.job.")))
    {
        handleRosyEvent(type, payload, event.value("conversationId").toString());
    }
    else if (type == QStringLiteral("library.snapshot"))
    {
        refreshLibrary(payload);
    }
    else if (type == QStringLiteral("workspace.selected"))
    {
        m_workspaceId = payload.value("id").toString();
        m_workspacePath = payload.value("path").toString();
        runTool(QStringLiteral("files.list"));
    }
    else if (type == QStringLiteral("conversation.loaded"))
    {
        const auto summary = payload.value("summary").toObject();
        m_conversationId = summary.value("id").toString();
        m_workspaceId = summary.value("workspaceId").toString();
        m_workspacePath.clear();
        for (const auto& value : m_workspaceSummaries)
        {
            const auto workspace = value.toObject();
            if (workspace.value("id").toString() == m_workspaceId)
            {
                m_workspacePath = workspace.value("path").toString();
                break;
            }
        }
        m_conversation->clear();
        for (const auto& value : payload.value("messages").toArray())
        {
            const auto message = value.toObject();
            const auto role = message.value("role").toString();
            appendSpeaker(role == QStringLiteral("user") ? QStringLiteral("You")
                                                          : QStringLiteral("Ella"),
                          role == QStringLiteral("user") ? EllaDesign::Color::Lavender
                                                          : EllaDesign::Color::Accent);
            appendDelta(message.value("content").toString());
        }
        for (const auto& value : payload.value("artifacts").toArray())
        {
            const auto artifact = value.toObject();
            if (artifact.value("kind").toString() != QStringLiteral("rosy.clip-batch"))
                continue;
            QJsonParseError parseError;
            const auto artifactPayload = QJsonDocument::fromJson(
                artifact.value("payloadJson").toString().toUtf8(), &parseError);
            if (parseError.error != QJsonParseError::NoError || !artifactPayload.isObject())
                continue;
            const auto batch = artifactPayload.object();
            m_conversation->appendRosyBatch(
                artifact.value("title").toString(QStringLiteral("Rosy generated clips")),
                batch.value("outputDirectory").toString(), batch.value("clips").toArray());
        }
        const auto mode = summary.value("mode").toString();
        const auto localOnly = summary.value("localOnly").toBool();
        const QSignalBlocker modeSignals(m_modeCombo);
        const QSignalBlocker profileSignals(m_profileCombo);
        if (findBrainMode(mode) >= 0)
            m_modeCombo->setCurrentIndex(findBrainMode(mode));
        const auto profile = m_profileCombo->findData(summary.value("profileId").toString());
        if (profile >= 0)
            m_profileCombo->setCurrentIndex(profile);
        m_localOnlyCheck->setChecked(localOnly);
        m_localOnlyCheck->setEnabled(!localOnly);
        m_modeCombo->setEnabled(!localOnly);
        updateModePresentation();
        setConversationActive(true);
        m_input->setFocus();
    }
    else if (type == QStringLiteral("naturalness.metrics"))
    {
        m_lastNaturalnessMetrics = payload;
        if (m_naturalnessMetrics)
            m_naturalnessMetrics->setText(naturalnessSummary(payload));
        if (QSettings().value(QStringLiteral("developer/naturalnessDebug"), false).toBool())
        {
            appendDiagnostic(
                QStringLiteral("Naturalness · %1 · repetition %2 · narration %3%")
                    .arg(payload.value("detectedTone").toString())
                    .arg(payload.value("repetitionScore").toDouble(), 0, 'f', 3)
                    .arg(payload.value("narrationPercentage").toDouble(), 0, 'f', 1));
        }
    }
    else if (type == QStringLiteral("tool.catalog"))
    {
        if (m_skillsList)
        {
            m_skillsList->clear();
            for (const auto& value : payload.value("tools").toArray())
            {
                const auto tool = value.toObject();
                auto* item = new QListWidgetItem(
                    QStringLiteral("%1\n%2").arg(tool.value("name").toString(),
                                                 tool.value("description").toString()),
                    m_skillsList);
                item->setToolTip(QStringLiteral("Permission: %1 · Risk: %2")
                                     .arg(tool.value("permissionRequirement").toString(),
                                          tool.value("riskLevel").toString()));
            }
        }
    }
    else if (type == QStringLiteral("memory.snapshot"))
    {
        if (m_memoryList)
        {
            m_memoryList->clear();
            for (const auto& value : payload.value("items").toArray())
            {
                const auto memory = value.toObject();
                auto* item = new QListWidgetItem(memory.value("content").toString(), m_memoryList);
                item->setData(Qt::UserRole, memory.value("id").toInteger());
                if (!memory.value("projectPath").toString().isEmpty())
                    item->setToolTip(memory.value("projectPath").toString());
            }
        }
    }
    else if (type == QStringLiteral("rosy.preview.ready"))
    {
        if (event.value("messageId").toString() != m_rosyPreviewRequestId)
            return;
        const auto seconds = payload.value("durationSeconds").toDouble();
        m_rosyPreviewTitle->setText(payload.value("title").toString());
        m_rosyPreviewDetails->setText(
            QStringLiteral("%1 · %2:%3 · Video linked")
                .arg(payload.value("channel").toString())
                .arg(static_cast<int>(seconds) / 60)
                .arg(static_cast<int>(seconds) % 60, 2, 10, QLatin1Char('0')));
        m_rosyGenerate->setEnabled(m_rosyAvailable && m_rosyRequestId.isEmpty());
        const auto thumbnailUrl = payload.value("thumbnailUrl").toString();
        if (!thumbnailUrl.isEmpty())
        {
            auto* reply = m_network->get(QNetworkRequest(QUrl(thumbnailUrl)));
            const auto previewId = m_rosyPreviewRequestId;
            connect(reply, &QNetworkReply::finished, this,
                    [this, reply, previewId]
                    {
                        if (previewId == m_rosyPreviewRequestId && reply->error() == QNetworkReply::NoError)
                        {
                            QPixmap pixmap;
                            pixmap.loadFromData(reply->readAll());
                            m_rosyThumbnail->setPixmap(pixmap.scaled(
                                192, 108, Qt::KeepAspectRatio, Qt::SmoothTransformation));
                        }
                        reply->deleteLater();
                    });
        }
    }
    else if (type == QStringLiteral("rosy.preview.failed"))
    {
        if (event.value("messageId").toString() == m_rosyPreviewRequestId && m_rosyPreviewDetails)
        {
            m_rosyPreviewTitle->setText(QStringLiteral("Could not link this video"));
            m_rosyPreviewDetails->setText(payload.value("message").toString());
            m_rosyGenerate->setEnabled(false);
        }
    }
    else if (type == QStringLiteral("tool.activity.start"))
    {
        const auto tool = payload.value("name").toString();
        const auto friendly = tool.startsWith(QStringLiteral("files."))
                                  ? QStringLiteral("Ella is checking the project files")
                              : tool.startsWith(QStringLiteral("project."))
                                  ? QStringLiteral("Ella is working with the project")
                                  : QStringLiteral("Ella is using %1").arg(tool);
        setPresentationState(PresentationState::Acting, friendly);
    }
    else if (type == QStringLiteral("tool.confirmation.required"))
    {
        setPresentationState(PresentationState::WaitingForPermission,
                             QStringLiteral("Ella needs your permission to continue"));
        const auto risk = payload.value("riskLevel").toString();
        const auto answer = QMessageBox::warning(
            this, QStringLiteral("Confirm Ella action"),
            QStringLiteral("%1\n\nRisk: %2\n\nRun this action in the selected workspace?")
                .arg(payload.value("description").toString(), risk),
            QMessageBox::Yes | QMessageBox::Cancel, QMessageBox::Cancel);
        if (answer == QMessageBox::Yes)
        {
            m_brain->requestTool(
                payload.value("name").toString(), payload.value("parameters").toObject(),
                payload.value("workspacePath").toString(), payload.value("profileId").toString(),
                event.value("conversationId").toString(), event.value("messageId").toString(),
                true);
        }
        else
        {
            m_toolActivity->setText(QStringLiteral("Action cancelled by user."));
            setPresentationState(PresentationState::Idle,
                                 QStringLiteral("The action was cancelled"));
        }
    }
    else if (type == QStringLiteral("tool.result"))
    {
        handleToolResult(payload);
        setPresentationState(PresentationState::Idle,
                             QStringLiteral("Ella finished the task"));
    }
    else if (type == QStringLiteral("response.start"))
    {
        appendSpeaker(QStringLiteral("Ella"), EllaDesign::Color::Accent);
        setPresentationState(PresentationState::Thinking,
                             QStringLiteral("Ella is composing a response"));
        m_smokeStreamStarted = true;
    }
    else if (type == QStringLiteral("response.delta"))
    {
        const auto delta = payload.value("delta").toString();
        m_currentResponseText += delta;
        traceUi(QStringLiteral("mainwindow.delta"), QStringLiteral("sequence=%1 chunk=%2")
                                                        .arg(payload.value("sequence").toInt())
                                                        .arg(delta));
        appendDelta(delta);
        m_smokeReceivedDelta = m_smokeReceivedDelta || !delta.isEmpty();
    }
    else if (type == QStringLiteral("response.end"))
    {
        traceUi(QStringLiteral("mainwindow.complete"),
                QStringLiteral("events=%1 final=%2")
                    .arg(payload.value("tokenEvents").toInt())
                    .arg(m_currentResponseText));
        m_activeMessageId.clear();
        if (m_voiceTurn && !m_ttsAvailable)
        {
            m_voiceTurn = false;
        }
        m_sendButton->setEnabled(true);
        m_stopButton->hide();
        m_sendButton->show();
        setPresentationState(PresentationState::Idle,
                             QStringLiteral("Response complete"));
        m_brain->requestLibrary();
        if (payload.value("localOnly").toBool())
        {
            m_localOnlyCheck->setChecked(true);
            m_localOnlyCheck->setEnabled(false);
            m_modeCombo->setEnabled(false);
        }
        if (m_smokeMode)
        {
            if (!m_smokePrompts.isEmpty())
            {
                const auto nextPrompt = m_smokePrompts.takeFirst();
                QTimer::singleShot(0, this,
                                   [this, nextPrompt]
                                   {
                                       m_input->setPlainText(nextPrompt);
                                       submitMessage();
                                   });
            }
            else
            {
                m_smokeFinished = true;
                const auto screenshot = qEnvironmentVariable("ELLA_SMOKE_SCREENSHOT");
                if (!screenshot.isEmpty())
                    grab().save(screenshot);
                QApplication::quit();
            }
        }
        else if (m_continuousVoice && !m_ttsAvailable)
        {
            QTimer::singleShot(250, this, &MainWindow::beginContinuousListening);
        }
    }
    else if (type == QStringLiteral("voice.capture.started"))
    {
        m_voiceCapturing = true;
        m_voiceTurn = true;
        setPresentationState(PresentationState::Listening,
                             QStringLiteral("Ella is listening on this device"));
        m_micButton->setText(QStringLiteral("■"));
        m_micButton->setToolTip(QStringLiteral("Stop and transcribe"));
        m_voiceTelemetry->setText(QStringLiteral("MICROPHONE  ●  LISTENING\n"
                                                 "TRANSCRIPTION  LOCAL / WHISPER.CPP\n"
                                                 "TTS  NOT CONFIGURED"));
    }
    else if (type == QStringLiteral("voice.capture.stopped"))
    {
        m_voiceCapturing = false;
        setPresentationState(PresentationState::Transcribing,
                             QStringLiteral("Ella is transcribing locally"));
        m_micButton->setText(QStringLiteral("◉"));
    }
    else if (type == QStringLiteral("voice.transcription"))
    {
        setPresentationState(PresentationState::Routing,
                             QStringLiteral("Ella understood you and is choosing a route"));
        m_micButton->setEnabled(m_voiceAvailable);
        m_voiceTelemetry->setText(QStringLiteral("MICROPHONE  ●  READY\n"
                                                 "TRANSCRIPTION  LOCAL / WHISPER.CPP\n"
                                                 "TTS  NOT CONFIGURED"));
        m_input->setPlainText(payload.value("text").toString());
        submitMessage();
    }
    else if (type == QStringLiteral("voice.output.started"))
    {
        setPresentationState(PresentationState::Speaking,
                             QStringLiteral("Ella is speaking"));
        m_voiceTelemetry->setText(
            QStringLiteral("MICROPHONE  %1\n"
                           "TRANSCRIPTION  LOCAL / WHISPER.CPP\n"
                           "TTS  ● SPEAKING / %2")
                .arg(m_voiceAvailable ? QStringLiteral("● READY") : QStringLiteral("○ UNAVAILABLE"),
                     payload.value("requestedEngine").toString().toUpper()));
    }
    else if (type == QStringLiteral("voice.output.completed") ||
             type == QStringLiteral("voice.output.stopped"))
    {
        m_voiceTurn = false;
        setPresentationState(PresentationState::Idle,
                             QStringLiteral("Ella is ready"));
        m_voiceTelemetry->setText(
            QStringLiteral("MICROPHONE  %1\n"
                           "TRANSCRIPTION  %2\n"
                           "TTS  %3")
                .arg(m_voiceAvailable ? QStringLiteral("● READY") : QStringLiteral("○ UNAVAILABLE"),
                     m_voiceAvailable ? QStringLiteral("LOCAL / WHISPER.CPP")
                                      : QStringLiteral("NOT CONFIGURED"),
                     m_ttsAvailable ? QStringLiteral("● READY")
                                    : QStringLiteral("○ NOT CONFIGURED")));
        if (type == QStringLiteral("voice.output.completed") && m_continuousVoice)
        {
            QTimer::singleShot(250, this, &MainWindow::beginContinuousListening);
        }
    }
    else if (type == QStringLiteral("error"))
    {
        traceUi(QStringLiteral("mainwindow.error"),
                QStringLiteral("code=%1 message=%2")
                    .arg(payload.value("code").toString(), payload.value("message").toString()));
        m_activeMessageId.clear();
        const auto message =
            payload.value("message").toString(QStringLiteral("Unknown brain error."));
        if (payload.value("rosy").toBool())
        {
            if (m_rosyGenerate)
                m_rosyGenerate->setEnabled(m_rosyAvailable);
            if (m_rosyStatus)
                m_rosyStatus->setText(message);
            if (m_rosyProgress)
                m_rosyProgress->setValue(0);
            m_rosyRequestId.clear();
            if (m_rosyDialog && !m_rosyDialog->isVisible())
            {
                updateRosyBackgroundIndicator(true);
                if (m_rosyTray)
                {
                    m_rosyTray->showMessage(
                        QStringLiteral("Rosy needs attention"), message,
                        QSystemTrayIcon::Warning, 5000);
                }
            }
            m_toolActivity->setText(QStringLiteral("Rosy needs attention: %1").arg(message));
            setPresentationState(PresentationState::Error,
                                 QStringLiteral("Rosy could not finish the clips"));
            return;
        }
        m_toolActivity->setText(
            QStringLiteral("Brain error: %1\n%2").arg(payload.value("code").toString(), message));
        setPresentationState(PresentationState::Error,
                             QStringLiteral("Ella needs attention: %1").arg(message));
        appendSpeaker(QStringLiteral("Ella · Error"), EllaDesign::Color::Error);
        appendDelta(message);
        m_sendButton->setEnabled(m_brain->isConnected());
        m_stopButton->hide();
        m_sendButton->show();
        m_voiceCapturing = false;
        m_voiceTurn = false;
        m_micButton->setText(QStringLiteral("◉"));
        m_micButton->setEnabled(m_voiceAvailable);
        if (m_smokeMode)
        {
            QApplication::exit(1);
        }
    }
}

void MainWindow::updateModePresentation()
{
    if (!m_modeCombo || !m_activeBrainLabel || !m_privacyLabel)
    {
        return;
    }
    const auto mode = selectedBrainMode();
    const auto localMode = isLocalMode(mode);
    const auto adultRoleplay = mode == AdultRoleplayMode;
    m_activeBrainLabel->setText(mode);
    if (m_scopeLabel)
        m_scopeLabel->setText(localMode ? QStringLiteral("Local • Private")
                                        : QStringLiteral("Cloud • ChatGPT"));
    if (m_runtimeTelemetry)
    {
        const auto gpuSetting = qEnvironmentVariable("ELLA_LOCAL_GPU", "true").toLower();
        const auto gpuEnabled = gpuSetting != "false" && gpuSetting != "0" && gpuSetting != "off";
        m_runtimeTelemetry->setText(
            QStringLiteral("Qt 6 native desktop\n\n%1\n\n%2%3")
                .arg(localMode ? "llama.cpp · local inference" : "ChatGPT / Codex")
                .arg(adultRoleplay ? "Adult fictional roleplay · local only"
                                   : (localMode ? "Prompts stay on this computer"
                                                : "Messages are sent to ChatGPT"))
                .arg(localMode && gpuEnabled ? "\n\nGPU offload · enabled" : ""));
    }
    if (m_modelLabel)
    {
        const auto path = qEnvironmentVariable("ELLA_LOCAL_MODEL");
        m_modelLabel->setText(
            localMode ? (qEnvironmentVariableIsEmpty("ELLA_LLAMA_ENDPOINT")
                             ? (path.isEmpty() ? QStringLiteral("Choose a model from your library")
                                               : QFileInfo(path).completeBaseName())
                             : QStringLiteral("External local server"))
                      : QStringLiteral("GPT-5.6 Sol%1")
                            .arg(mode == "SOL + ASTRA" ? " · Astra review" : ""));
        m_modelLabel->setToolTip(localMode ? path : QString());
    }
    if (adultRoleplay)
    {
        m_privacyLabel->setText(QStringLiteral("Local • Private • Adult profile"));
        m_privacyLabel->setProperty("tone", QStringLiteral("warning"));
    }
    else if (mode == QStringLiteral("LOCAL"))
    {
        m_privacyLabel->setText(m_localAvailable ? QStringLiteral("Prompts and memory stay on-device")
                                                 : QStringLiteral("Choose a GGUF model to begin locally"));
        m_privacyLabel->setProperty("tone", QStringLiteral("success"));
    }
    else if (mode == QStringLiteral("SOL + ASTRA"))
    {
        m_privacyLabel->setText(m_reviewAvailable
                                    ? QStringLiteral("Cloud response • Astra verification")
                                    : QStringLiteral("Cloud response • Reviewer unavailable"));
        m_privacyLabel->setProperty("tone", QStringLiteral("warning"));
    }
    else
    {
        m_privacyLabel->setText(QStringLiteral("Messages may leave this device through ChatGPT"));
        m_privacyLabel->setProperty("tone", QStringLiteral("warning"));
    }
    m_privacyLabel->style()->unpolish(m_privacyLabel);
    m_privacyLabel->style()->polish(m_privacyLabel);
}

void MainWindow::appendSpeaker(const QString& speaker, const QColor& color)
{
    m_conversation->appendSpeaker(speaker, color);
}

void MainWindow::appendDelta(const QString& text)
{
    m_conversation->appendStreamText(text);
}

void MainWindow::showSettings()
{
    if (!m_activeMessageId.isEmpty() || m_voiceCapturing)
    {
        QMessageBox::information(
            this, "Ella", "Finish the current response or voice capture before changing settings.");
        return;
    }
    QDialog dialog(this);
    dialog.setWindowTitle(QStringLiteral("Ella Settings"));
    dialog.resize(760, 700);
    auto* outer = new QVBoxLayout(&dialog);
    auto* scroll = new QScrollArea;
    scroll->setWidgetResizable(true);
    auto* content = new QWidget;
    auto* layout = new QFormLayout(content);
    layout->setSpacing(12);
    scroll->setWidget(content);
    outer->addWidget(scroll);

    auto* modelRow = new QWidget;
    auto* modelLayout = new QHBoxLayout(modelRow);
    modelLayout->setContentsMargins(0, 0, 0, 0);
    auto* modelPath = new QLineEdit(qEnvironmentVariable("ELLA_LOCAL_MODEL"));
    modelPath->setPlaceholderText(QStringLiteral("/path/to/model.gguf"));
    auto* browseModel = new QPushButton(QStringLiteral("Browse…"));
    connect(browseModel, &QPushButton::clicked, &dialog,
            [this, modelPath]
            {
                const auto selected = QFileDialog::getOpenFileName(
                    this, QStringLiteral("Select a GGUF model"), modelPath->text(),
                    QStringLiteral("GGUF models (*.gguf)"));
                if (!selected.isEmpty())
                {
                    modelPath->setText(selected);
                }
            });
    modelLayout->addWidget(modelPath, 1);
    modelLayout->addWidget(browseModel);

    auto* serverRow = new QWidget;
    auto* serverLayout = new QHBoxLayout(serverRow);
    serverLayout->setContentsMargins(0, 0, 0, 0);
    auto* serverPath = new QLineEdit(qEnvironmentVariable("ELLA_LLAMA_SERVER"));
    serverPath->setPlaceholderText(QStringLiteral("Auto-detect llama-server"));
    auto* browseServer = new QPushButton(QStringLiteral("Browse…"));
    connect(browseServer, &QPushButton::clicked, &dialog,
            [this, serverPath]
            {
                const auto selected = QFileDialog::getOpenFileName(
                    this, QStringLiteral("Select llama-server"), serverPath->text());
                if (!selected.isEmpty())
                {
                    serverPath->setText(selected);
                }
            });
    serverLayout->addWidget(serverPath, 1);
    serverLayout->addWidget(browseServer);

    auto* endpoint = new QLineEdit(qEnvironmentVariable("ELLA_LLAMA_ENDPOINT"));
    endpoint->setPlaceholderText(QStringLiteral("Optional: http://127.0.0.1:8080"));
    auto* reasoning = new QComboBox;
    reasoning->addItem(QStringLiteral("Faster replies — thinking off (recommended)"),
                       QStringLiteral("off"));
    reasoning->addItem(QStringLiteral("Think before replying"), QStringLiteral("on"));
    reasoning->setCurrentIndex(
        qMax(0, reasoning->findData(qEnvironmentVariable("ELLA_LOCAL_REASONING"))));
    reasoning->setToolTip(
        QStringLiteral("For Ella-managed llama.cpp. Thinking is off by default so reasoning-only "
                       "models do not consume the entire response before producing an answer."));
    auto* useGpu = new QCheckBox(QStringLiteral("Use available GPU acceleration"));
    const auto gpuSetting = qEnvironmentVariable("ELLA_LOCAL_GPU", "true").toLower();
    useGpu->setChecked(gpuSetting != "false" && gpuSetting != "0" && gpuSetting != "off");
    useGpu->setToolTip(
        QStringLiteral("Offloads model layers to the accelerator reported by llama.cpp."));
    auto* adultRoleplayPreference = new QCheckBox(
        QStringLiteral("I am 18+, and Ella's companion persona is 18+. Enable local Adult "
                       "Roleplay."));
    adultRoleplayPreference->setObjectName(QStringLiteral("adultRoleplayPreference"));
    adultRoleplayPreference->setChecked(m_adultRoleplayEnabled);
    adultRoleplayPreference->setToolTip(
        QStringLiteral("Stored only in Ella's local settings. You can disable it at any time."));
    auto* adultRoleplayNote = new QLabel(
        QStringLiteral("Local models may still apply their own behavior. Content involving minors, "
                       "coercion, exploitation, sexual violence, or identifiable real people "
                       "remains outside this mode."));
    adultRoleplayNote->setWordWrap(true);
    adultRoleplayNote->setObjectName(QStringLiteral("settingsNote"));

    auto* whisperCli = new QLineEdit(qEnvironmentVariable("ELLA_WHISPER_CLI"));
    whisperCli->setPlaceholderText(QStringLiteral("Auto-detect whisper-cli"));
    auto* whisperModel = new QLineEdit(qEnvironmentVariable("ELLA_WHISPER_MODEL"));
    whisperModel->setPlaceholderText(QStringLiteral("/path/to/whisper-model.bin"));
    auto* browseWhisper = new QPushButton(QStringLiteral("Browse Whisper model…"));
    connect(browseWhisper, &QPushButton::clicked, &dialog,
            [this, whisperModel]
            {
                const auto selected = QFileDialog::getOpenFileName(
                    this, QStringLiteral("Select a whisper.cpp model"), whisperModel->text(),
                    QStringLiteral("whisper.cpp models (*.bin)"));
                if (!selected.isEmpty())
                {
                    whisperModel->setText(selected);
                }
            });
    auto* vadModel = new QLineEdit(qEnvironmentVariable("ELLA_WHISPER_VAD_MODEL"));
    vadModel->setPlaceholderText(QStringLiteral("Optional VAD model"));
    auto* ttsEnabled = new QCheckBox(QStringLiteral("Speak Ella responses"));
    ttsEnabled->setChecked(qEnvironmentVariable("ELLA_TTS_ENABLED") == QStringLiteral("true") ||
                           qEnvironmentVariable("ELLA_TTS_ENABLED") == QStringLiteral("1"));
    auto* chatterboxRunner = new QLineEdit(qEnvironmentVariable("ELLA_CHATTERBOX_RUNNER"));
    chatterboxRunner->setPlaceholderText(QStringLiteral("Chatterbox Ella runner executable"));
    auto* kokoroRunner = new QLineEdit(qEnvironmentVariable("ELLA_KOKORO_RUNNER"));
    kokoroRunner->setPlaceholderText(QStringLiteral("Optional Kokoro runner executable"));
    auto* voicePath = new QLineEdit(qEnvironmentVariable("ELLA_TTS_VOICE"));
    voicePath->setPlaceholderText(QStringLiteral("Optional authorized voice reference"));
    auto* voiceAuthorized =
        new QCheckBox(QStringLiteral("I have the rights or permission to use this voice"));
    voiceAuthorized->setChecked(qEnvironmentVariable("ELLA_TTS_VOICE_AUTHORIZED") ==
                                QStringLiteral("true"));
    auto* continuousVoice = new QCheckBox(QStringLiteral("Continue listening after Ella responds"));
    continuousVoice->setChecked(m_continuousVoice);
    auto* globalShortcut =
        new QCheckBox(QStringLiteral("Enable compositor-approved global shortcut"));
    globalShortcut->setChecked(
        QSettings().value(QStringLiteral("system/globalShortcut"), false).toBool());
    globalShortcut->setEnabled(m_globalShortcut != nullptr && m_globalShortcut->supported());
    auto* cycles = new QSpinBox;
    cycles->setRange(1, 8);
    cycles->setValue(qEnvironmentVariableIntValue("ELLA_MAX_REVISION_CYCLES") > 0
                         ? qEnvironmentVariableIntValue("ELLA_MAX_REVISION_CYCLES")
                         : 3);
    layout->addRow(QStringLiteral("Local GGUF model"), modelRow);
    layout->addRow(QStringLiteral("llama-server"), serverRow);
    layout->addRow(QStringLiteral("Loopback endpoint"), endpoint);
    layout->addRow(QStringLiteral("Local thinking"), reasoning);
    layout->addRow(QStringLiteral("Acceleration"), useGpu);
    layout->addRow(QStringLiteral("Adult Roleplay"), adultRoleplayPreference);
    layout->addRow(QString(), adultRoleplayNote);
    layout->addRow(QStringLiteral("whisper-cli"), whisperCli);
    layout->addRow(QStringLiteral("Whisper model"), whisperModel);
    layout->addRow(QString(), browseWhisper);
    layout->addRow(QStringLiteral("Whisper VAD model"), vadModel);
    layout->addRow(QStringLiteral("Voice output"), ttsEnabled);
    layout->addRow(QStringLiteral("Chatterbox runner"), chatterboxRunner);
    layout->addRow(QStringLiteral("Kokoro runner"), kokoroRunner);
    layout->addRow(QStringLiteral("Voice reference"), voicePath);
    layout->addRow(QStringLiteral("Voice authorization"), voiceAuthorized);
    layout->addRow(QStringLiteral("Conversation mode"), continuousVoice);
    layout->addRow(QStringLiteral("Wayland shortcut"), globalShortcut);
    auto* socket = new QLabel(m_brain->socketPath());
    socket->setTextInteractionFlags(Qt::TextSelectableByMouse);
    layout->addRow(QStringLiteral("Max revision cycles"), cycles);
    layout->addRow(QStringLiteral("Protected IPC socket"), socket);
    auto* buttons = new QDialogButtonBox(QDialogButtonBox::Save | QDialogButtonBox::Cancel);
    connect(buttons, &QDialogButtonBox::rejected, &dialog, &QDialog::reject);
    connect(buttons, &QDialogButtonBox::accepted, &dialog, &QDialog::accept);
    outer->addWidget(buttons);
    if (dialog.exec() != QDialog::Accepted)
    {
        return;
    }

    QSettings settings;
    const auto saveSetting =
        [&settings](const char* environmentName, const char* settingName, const QString& value)
    {
        settings.setValue(QString::fromUtf8(settingName), value);
        if (value.isEmpty())
        {
            qunsetenv(environmentName);
        }
        else
        {
            qputenv(environmentName, value.toUtf8());
        }
    };
    saveSetting("ELLA_LOCAL_MODEL", "local/modelPath", modelPath->text().trimmed());
    saveSetting("ELLA_LLAMA_SERVER", "local/serverPath", serverPath->text().trimmed());
    saveSetting("ELLA_LLAMA_ENDPOINT", "local/endpoint", endpoint->text().trimmed());
    saveSetting("ELLA_LOCAL_REASONING", "local/reasoning", reasoning->currentData().toString());
    saveSetting("ELLA_LOCAL_GPU", "local/useGpu",
                useGpu->isChecked() ? QStringLiteral("true") : QStringLiteral("false"));
    saveSetting("ELLA_MAX_REVISION_CYCLES", "review/maxCycles", QString::number(cycles->value()));
    const auto wasAdultRoleplayEnabled = m_adultRoleplayEnabled;
    m_adultRoleplayEnabled = adultRoleplayPreference->isChecked();
    settings.setValue(QStringLiteral("privacy/adultRoleplayEnabled"), m_adultRoleplayEnabled);
    const auto adultModeIndex = findBrainMode(AdultRoleplayMode);
    if (m_adultRoleplayEnabled && adultModeIndex < 0)
    {
        m_modeCombo->addItem(QStringLiteral("LOCAL • ADULT"), AdultRoleplayMode);
    }
    if (!m_adultRoleplayEnabled && adultModeIndex >= 0)
    {
        if (selectedBrainMode() == AdultRoleplayMode)
        {
            m_modeCombo->setCurrentIndex(findBrainMode(QStringLiteral("LOCAL")));
        }
        m_modeCombo->removeItem(findBrainMode(AdultRoleplayMode));
    }
    else if (m_adultRoleplayEnabled && !wasAdultRoleplayEnabled)
    {
        m_modeCombo->setCurrentIndex(findBrainMode(AdultRoleplayMode));
        m_localOnlyCheck->setChecked(true);
    }
    saveSetting("ELLA_WHISPER_CLI", "voice/whisperCli", whisperCli->text().trimmed());
    saveSetting("ELLA_WHISPER_MODEL", "voice/whisperModel", whisperModel->text().trimmed());
    saveSetting("ELLA_WHISPER_VAD_MODEL", "voice/vadModel", vadModel->text().trimmed());
    saveSetting("ELLA_TTS_ENABLED", "voice/ttsEnabled",
                ttsEnabled->isChecked() ? QStringLiteral("true") : QStringLiteral("false"));
    saveSetting("ELLA_CHATTERBOX_RUNNER", "voice/chatterboxRunner",
                chatterboxRunner->text().trimmed());
    saveSetting("ELLA_KOKORO_RUNNER", "voice/kokoroRunner", kokoroRunner->text().trimmed());
    saveSetting("ELLA_TTS_VOICE", "voice/voicePath", voicePath->text().trimmed());
    saveSetting("ELLA_TTS_VOICE_AUTHORIZED", "voice/voiceAuthorized",
                voiceAuthorized->isChecked() ? QStringLiteral("true") : QStringLiteral("false"));
    settings.setValue(QStringLiteral("voice/continuous"), continuousVoice->isChecked());
    m_continuousVoice = continuousVoice->isChecked();
    settings.setValue(QStringLiteral("system/globalShortcut"), globalShortcut->isChecked());
    if (globalShortcut->isChecked())
    {
        m_globalShortcut->requestActivationShortcut();
    }
    else
    {
        m_globalShortcut->disable();
    }
    m_toolActivity->setText(QStringLiteral("Restarting brain with updated settings…"));
    setPresentationState(PresentationState::Offline,
                         QStringLiteral("Applying settings and restarting Ella’s brain…"));
    m_brain->restart();
    updateModePresentation();
}

void MainWindow::showModelLibrary()
{
    QDialog dialog(this);
    dialog.setWindowTitle(QStringLiteral("Ella — Local model library"));
    dialog.setObjectName("modelLibraryDialog");
    dialog.resize(850, 600);
    auto* layout = new QVBoxLayout(&dialog);
    layout->setContentsMargins(24, 24, 24, 24);
    layout->setSpacing(16);
    auto* title = new QLabel(QStringLiteral("Your models. Your machine."));
    title->setObjectName("libraryTitle");
    layout->addWidget(title);
    m_librarySummary = new QLabel(QStringLiteral("Finding downloaded GGUF models…"));
    m_librarySummary->setWordWrap(true);
    layout->addWidget(m_librarySummary);
    auto* search = new QLineEdit;
    search->setPlaceholderText(QStringLiteral("Search your local models…"));
    layout->addWidget(search);
    m_modelList = new QListWidget;
    m_modelList->setObjectName("localModelList");
    m_modelList->setWordWrap(true);
    m_modelList->setHorizontalScrollBarPolicy(Qt::ScrollBarAlwaysOff);
    layout->addWidget(m_modelList, 1);
    auto* row = new QHBoxLayout;
    auto* folder = new QPushButton(QStringLiteral("Add folder…"));
    auto* refresh = new QPushButton(QStringLiteral("Refresh"));
    auto* use = new QPushButton(QStringLiteral("Use locally"));
    use->setObjectName("libraryButton");
    use->setEnabled(false);
    row->addWidget(folder);
    row->addWidget(refresh);
    row->addStretch();
    row->addWidget(use);
    layout->addLayout(row);
    connect(search, &QLineEdit::textChanged, &dialog,
            [this](const QString& query)
            {
                for (int i = 0; i < m_modelList->count(); ++i)
                    m_modelList->item(i)->setHidden(
                        !m_modelList->item(i)->text().contains(query, Qt::CaseInsensitive));
            });
    connect(m_modelList, &QListWidget::currentRowChanged, &dialog,
            [use](int i) { use->setEnabled(i >= 0); });
    connect(refresh, &QPushButton::clicked, &dialog,
            [this, search]
            {
                search->clear();
                refreshModels();
            });
    connect(folder, &QPushButton::clicked, &dialog,
            [this, &dialog, search]
            {
                const auto path = QFileDialog::getExistingDirectory(&dialog, "Add a model folder");
                if (path.isEmpty())
                    return;
                QSettings settings;
                auto roots = settings.value("local/modelDirectories").toStringList();
                if (!roots.contains(path))
                    roots.append(path);
                settings.setValue("local/modelDirectories", roots);
                search->clear();
                refreshModels();
            });
    connect(use, &QPushButton::clicked, &dialog,
            [this, &dialog]
            {
                const auto* item = m_modelList->currentItem();
                if (!item || item->isHidden())
                    return;
                const auto path = item->data(Qt::UserRole).toString();
                dialog.accept();
                useLocalModel(path);
            });
    refreshModels();
    dialog.exec();
    m_modelList = nullptr;
    m_librarySummary = nullptr;
}

void MainWindow::refreshModels()
{
    if (m_scanningModels || !m_modelList)
        return;
    m_scanningModels = true;
    m_librarySummary->setText(QStringLiteral("Scanning model folders…"));
    auto roots = defaultModelDirectories();
    roots.append(QSettings().value("local/modelDirectories").toStringList());
    const auto selected = qEnvironmentVariable("ELLA_LOCAL_MODEL");
    if (!selected.isEmpty())
        roots.append(QFileInfo(selected).absolutePath());
    roots.removeDuplicates();
    // Tie the result to this dialog; reopening must not receive an old scan.
    QPointer<QListWidget> targetList = m_modelList;
    auto* watcher = new QFutureWatcher<QList<LocalModel>>(this);
    connect(
        watcher, &QFutureWatcher<QList<LocalModel>>::finished, this,
        [this, watcher, targetList]
        {
            m_scanningModels = false;
            const auto models = watcher->result();
            watcher->deleteLater();
            if (!m_modelList || m_modelList != targetList)
            {
                refreshModels();
                return;
            }
            m_modelList->clear();
            for (const auto& model : models)
            {
                auto* item = new QListWidgetItem(
                    QStringLiteral("%1\n%2 GiB  ·  GGUF  ·  On this computer")
                        .arg(model.name)
                        .arg(static_cast<double>(model.bytes) / (1024 * 1024 * 1024), 0, 'f', 2),
                    m_modelList);
                item->setData(Qt::UserRole, model.path);
                item->setToolTip(model.path);
                if (model.path == qEnvironmentVariable("ELLA_LOCAL_MODEL"))
                    m_modelList->setCurrentItem(item);
            }
            m_librarySummary->setText(
                models.isEmpty()
                    ? QStringLiteral(
                          "No chat models found. Add a folder containing downloaded GGUF files.")
                    : QStringLiteral("%1 chat models found. Files stay in their original folders. "
                                     "Choose one to start a new LOCAL conversation.")
                          .arg(models.size()));
        });
    watcher->setFuture(QtConcurrent::run(discoverLocalModels, roots));
}

void MainWindow::useLocalModel(const QString& path)
{
    if (!m_activeMessageId.isEmpty() || m_voiceCapturing)
    {
        QMessageBox::information(
            this, "Ella", "Finish the current response or voice capture before switching models.");
        return;
    }
    if (!QFileInfo::exists(path))
    {
        QMessageBox::warning(this, "Model unavailable",
                             "This model file is no longer available. Refresh the library.");
        return;
    }
    const auto keepAdultRoleplayMode =
        m_adultRoleplayEnabled && selectedBrainMode() == AdultRoleplayMode;
    QSettings settings;
    settings.setValue("local/modelPath", path);
    settings.remove("local/endpoint");
    qputenv("ELLA_LOCAL_MODEL", path.toUtf8());
    qunsetenv("ELLA_LLAMA_ENDPOINT");
    m_conversationId = QUuid::createUuid().toString(QUuid::WithoutBraces);
    m_conversation->clear();
    setConversationActive(false);
    m_modeCombo->setEnabled(true);
    m_localOnlyCheck->setEnabled(true);
    m_localOnlyCheck->setChecked(true);
    m_modeCombo->setCurrentIndex(findBrainMode(keepAdultRoleplayMode ? AdultRoleplayMode
                                                                     : QStringLiteral("LOCAL")));
    m_toolActivity->setText(QStringLiteral("Selected %1. Loads on your first message.")
                                .arg(QFileInfo(path).completeBaseName()));
    setPresentationState(PresentationState::Offline,
                         QStringLiteral("Preparing the selected local model…"));
    m_brain->restart();
    updateModePresentation();
}

void MainWindow::beginContinuousListening()
{
    if (!m_continuousVoice || !m_voiceAvailable || m_voiceCapturing || !m_brain->isConnected())
    {
        return;
    }
    m_brain->startVoiceCapture(true);
}

void MainWindow::chooseWorkspace()
{
    const auto selected = QFileDialog::getExistingDirectory(
        this, QStringLiteral("Open Ella coding workspace"), m_workspacePath);
    if (selected.isEmpty())
    {
        return;
    }
    m_workspacePath = selected;
    const auto codingIndex = m_profileCombo->findData(QStringLiteral("coding"));
    if (codingIndex >= 0)
    {
        m_profileCombo->setCurrentIndex(codingIndex);
    }
    m_brain->addWorkspace(selected);
}

void MainWindow::runTool(const QString& name, const QJsonObject& parameters, bool confirmed,
                         const QString& requestId)
{
    if (m_workspacePath.isEmpty())
    {
        chooseWorkspace();
        return;
    }
    const auto id =
        requestId.isEmpty() ? QUuid::createUuid().toString(QUuid::WithoutBraces) : requestId;
    if (!m_brain->requestTool(name, parameters, m_workspacePath,
                              m_profileCombo->currentData().toString(), m_conversationId, id,
                              confirmed))
    {
        m_toolActivity->setText(QStringLiteral("Could not send the structured tool request."));
    }
}

void MainWindow::handleToolResult(const QJsonObject& payload)
{
    const auto name = payload.value("name").toString();
    const auto summary = payload.value("summary").toString();
    const auto output = payload.value("output").toString();
    m_toolActivity->setText(QStringLiteral("%1\n%2").arg(summary, output.left(1200)));

    if (name == QStringLiteral("files.list"))
    {
        m_projectFiles->clear();
        for (const auto& entryValue : payload.value("data").toArray())
        {
            const auto entry = entryValue.toObject();
            const auto isDirectory = entry.value("directory").toBool();
            auto* item =
                new QListWidgetItem((isDirectory ? QStringLiteral("▸ ") : QStringLiteral("  ")) +
                                        entry.value("path").toString(),
                                    m_projectFiles);
            item->setData(Qt::UserRole, entry.value("path").toString());
            item->setData(Qt::UserRole + 1, isDirectory);
        }
        return;
    }

    if (name == QStringLiteral("project.diff"))
    {
        QDialog dialog(this);
        dialog.setWindowTitle(QStringLiteral("Ella diff preview"));
        dialog.resize(950, 650);
        auto* layout = new QVBoxLayout(&dialog);
        auto* preview = new QPlainTextEdit(output);
        preview->setReadOnly(true);
        preview->setLineWrapMode(QPlainTextEdit::NoWrap);
        layout->addWidget(preview);
        auto* buttons = new QDialogButtonBox(QDialogButtonBox::Close);
        connect(buttons, &QDialogButtonBox::rejected, &dialog, &QDialog::reject);
        layout->addWidget(buttons);
        dialog.exec();
        return;
    }

    if (name == QStringLiteral("files.read"))
    {
        const auto fileData = payload.value("data").toObject();
        QDialog dialog(this);
        dialog.setWindowTitle(QStringLiteral("Edit %1").arg(fileData.value("path").toString()));
        dialog.resize(950, 650);
        auto* layout = new QVBoxLayout(&dialog);
        auto* editor = new QPlainTextEdit(output);
        editor->setLineWrapMode(QPlainTextEdit::NoWrap);
        layout->addWidget(editor);
        auto* buttons = new QDialogButtonBox(QDialogButtonBox::Save | QDialogButtonBox::Cancel);
        connect(buttons, &QDialogButtonBox::rejected, &dialog, &QDialog::reject);
        connect(buttons, &QDialogButtonBox::accepted, &dialog, &QDialog::accept);
        layout->addWidget(buttons);
        if (dialog.exec() == QDialog::Accepted)
        {
            runTool(QStringLiteral("files.write"),
                    {{QStringLiteral("path"), fileData.value("path")},
                     {QStringLiteral("content"), editor->toPlainText()},
                     {QStringLiteral("expectedSha256"), fileData.value("sha256")}});
        }
    }
}
