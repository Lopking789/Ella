#include "BrainConnection.hpp"

#include <QCoreApplication>
#include <QDateTime>
#include <QDebug>
#include <QDir>
#include <QFile>
#include <QFileInfo>
#include <QJsonDocument>
#include <QLocalSocket>
#include <QProcess>
#include <QProcessEnvironment>
#include <QStandardPaths>
#include <QTimer>
#include <QUuid>

#include <unistd.h>

namespace
{
bool diagnosticsEnabled()
{
    const auto value = qEnvironmentVariable("ELLA_DIAGNOSTICS").trimmed().toLower();
    return value == QStringLiteral("1") || value == QStringLiteral("true") ||
           value == QStringLiteral("on");
}

void traceBoundary(const QString& boundary, const QString& message)
{
    if (diagnosticsEnabled())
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
} // namespace

BrainConnection::BrainConnection(QString brainProgram, QObject* parent)
    : QObject(parent), m_brainProgram(std::move(brainProgram)), m_socketPath(createSocketPath()),
      m_authenticationToken(QUuid::createUuid().toString(QUuid::WithoutBraces) +
                            QUuid::createUuid().toString(QUuid::WithoutBraces)),
      m_process(new QProcess(this)), m_socket(new QLocalSocket(this)),
      m_retryTimer(new QTimer(this))
{
    m_process->setProcessChannelMode(QProcess::SeparateChannels);
    m_retryTimer->setInterval(50);

    connect(m_retryTimer, &QTimer::timeout, this, &BrainConnection::attemptConnection);
    connect(m_socket, &QLocalSocket::connected, this,
            [this]
            {
                m_retryTimer->stop();
                emit connectedChanged(true);
                sendEnvelope(makeEnvelope(
                    "hello", {{"client", "ella-ui"},
                              {"clientVersion", QCoreApplication::applicationVersion()},
                              {"authenticationToken", m_authenticationToken}}));
            });
    connect(m_socket, &QLocalSocket::disconnected, this, [this] { emit connectedChanged(false); });
    connect(m_socket, &QLocalSocket::readyRead, this, &BrainConnection::processIncomingData);
    connect(m_socket, &QLocalSocket::errorOccurred, this,
            [this](QLocalSocket::LocalSocketError error)
            {
                if (error != QLocalSocket::ServerNotFoundError &&
                    error != QLocalSocket::ConnectionRefusedError)
                {
                    emit diagnostic(
                        QStringLiteral("Local socket error: %1").arg(m_socket->errorString()));
                }
            });
    connect(m_process, &QProcess::errorOccurred, this,
            [this](QProcess::ProcessError)
            {
                emit diagnostic(
                    QStringLiteral("Brain process error: %1").arg(m_process->errorString()));
            });
    connect(m_process, &QProcess::readyReadStandardError, this,
            [this]
            {
                const auto message = QString::fromUtf8(m_process->readAllStandardError()).trimmed();
                if (!message.isEmpty())
                {
                    traceBoundary(QStringLiteral("brain.stderr"), message);
                    emit diagnostic(QStringLiteral("ella-brain: %1").arg(message));
                }
            });
    connect(m_process, qOverload<int, QProcess::ExitStatus>(&QProcess::finished), this,
            [this](int exitCode, QProcess::ExitStatus status)
            {
                m_retryTimer->stop();
                if (!m_shutdown)
                {
                    emit diagnostic(
                        QStringLiteral("Brain exited unexpectedly (code %1, status %2).")
                            .arg(exitCode)
                            .arg(static_cast<int>(status)));
                }
            });
}

BrainConnection::~BrainConnection()
{
    shutdownBlocking();
}

void BrainConnection::start()
{
    if (m_started)
    {
        return;
    }
    m_started = true;

    QFile::remove(m_socketPath);
    const auto backend = qEnvironmentVariable("ELLA_BRAIN_BACKEND", "auto");
    auto environment = QProcessEnvironment::systemEnvironment();
    environment.insert(QStringLiteral("ELLA_IPC_AUTH_TOKEN"), m_authenticationToken);
    if (!environment.contains(QStringLiteral("ELLA_PROFILES_DIR")))
    {
        const QStringList profileDirectories{
            QDir(QCoreApplication::applicationDirPath())
                .filePath(QStringLiteral("../share/ella/profiles")),
            QStringLiteral(ELLA_DEV_PROFILES_PATH)};
        for (const auto& directory : profileDirectories)
        {
            if (QDir(directory).exists())
            {
                environment.insert(QStringLiteral("ELLA_PROFILES_DIR"),
                                   QFileInfo(directory).absoluteFilePath());
                break;
            }
        }
    }
    if (!environment.contains(QStringLiteral("DOTNET_ROOT")))
    {
        const QStringList candidates{QDir::home().filePath(QStringLiteral(".dotnet/dotnet")),
                                     QDir(QCoreApplication::applicationDirPath())
                                         .filePath(QStringLiteral("../share/dotnet/dotnet")),
                                     QStringLiteral("/usr/share/dotnet/dotnet")};
        for (const auto& candidate : candidates)
        {
            const QFileInfo dotnet(candidate);
            if (dotnet.isExecutable())
            {
                environment.insert(QStringLiteral("DOTNET_ROOT"), dotnet.absolutePath());
                break;
            }
        }
    }
    if (!environment.contains(QStringLiteral("GGML_BACKEND_PATH")))
    {
        const QStringList backendDirectories{QDir(QCoreApplication::applicationDirPath())
                                                 .filePath(QStringLiteral("../%1/ella/ggml")
                                                               .arg(QStringLiteral(ELLA_INSTALL_LIBDIR))),
                                             QStringLiteral(ELLA_DEV_GGML_BACKEND_PATH)};
        for (const auto& directory : backendDirectories)
        {
            const auto backendLibrary =
                QDir(directory).filePath(QStringLiteral("libggml-vulkan.so"));
            if (QFileInfo::exists(backendLibrary))
            {
                environment.insert(QStringLiteral("GGML_BACKEND_PATH"),
                                   QFileInfo(backendLibrary).absoluteFilePath());
                break;
            }
        }
    }
    m_process->setProcessEnvironment(environment);
    m_process->start(m_brainProgram,
                     {QStringLiteral("--socket"), m_socketPath, QStringLiteral("--backend"),
                      backend, QStringLiteral("--parent-pid"),
                      QString::number(static_cast<qlonglong>(::getpid()))});
    if (!m_process->waitForStarted(3000))
    {
        emit diagnostic(QStringLiteral("Could not launch %1: %2")
                            .arg(m_brainProgram, m_process->errorString()));
        return;
    }

    m_retryTimer->start();
    attemptConnection();
}

bool BrainConnection::restart()
{
    const auto stopped = shutdownBlocking();
    m_socketPath = createSocketPath();
    m_readBuffer.clear();
    m_started = false;
    m_shutdown = false;
    start();
    return stopped && m_process->state() != QProcess::NotRunning;
}

bool BrainConnection::sendChat(const QString& text, const QString& brainMode,
                               const QString& profileId, bool localOnly, bool adultRoleplayEnabled,
                               const QString& conversationId, const QString& messageId,
                               const QString& workspaceId)
{
    traceBoundary(QStringLiteral("ui.chat.send"),
                  QStringLiteral("prompt=%1 mode=%2 messageId=%3").arg(text, brainMode, messageId));
    const QJsonObject payload{{"text", text},
                              {"brainMode", brainMode},
                              {"profileId", profileId},
                              {"localOnly", localOnly},
                              {"adultRoleplayEnabled", adultRoleplayEnabled},
                              {"workspaceId", workspaceId}};
    return sendEnvelope(makeEnvelope("chat.submit", payload, conversationId, messageId));
}

bool BrainConnection::requestLibrary()
{
    return sendEnvelope(makeEnvelope("library.request"));
}

bool BrainConnection::openConversation(const QString& conversationId)
{
    return sendEnvelope(makeEnvelope("conversation.open", {{"conversationId", conversationId}}));
}

bool BrainConnection::renameConversation(const QString& conversationId, const QString& title)
{
    return sendEnvelope(makeEnvelope(
        "conversation.rename", {{"conversationId", conversationId}, {"title", title}}));
}

bool BrainConnection::deleteConversation(const QString& conversationId)
{
    return sendEnvelope(makeEnvelope("conversation.delete", {{"conversationId", conversationId}}));
}

bool BrainConnection::moveConversation(const QString& conversationId, const QString& workspaceId)
{
    return sendEnvelope(makeEnvelope(
        "conversation.move", {{"conversationId", conversationId}, {"workspaceId", workspaceId}}));
}

bool BrainConnection::addWorkspace(const QString& path, const QString& name)
{
    return sendEnvelope(makeEnvelope("workspace.add", {{"path", path}, {"name", name}}));
}

bool BrainConnection::requestSkills()
{
    return sendEnvelope(makeEnvelope("tool.catalog.request"));
}

bool BrainConnection::requestMemories()
{
    return sendEnvelope(makeEnvelope("memory.list"));
}

bool BrainConnection::addMemory(const QString& content, const QString& projectPath, bool localOnly)
{
    return sendEnvelope(makeEnvelope("memory.add", {{"content", content},
                                                     {"projectPath", projectPath},
                                                     {"localOnly", localOnly}}));
}

bool BrainConnection::deleteMemory(qint64 id)
{
    return sendEnvelope(makeEnvelope("memory.delete", {{"id", id}}));
}

bool BrainConnection::startVoiceCapture(bool continuous)
{
    return sendEnvelope(makeEnvelope("voice.capture.start", {{"continuous", continuous}}));
}

bool BrainConnection::stopVoiceCapture()
{
    return sendEnvelope(makeEnvelope("voice.capture.stop"));
}

bool BrainConnection::requestTool(const QString& name, const QJsonObject& parameters,
                                  const QString& workspacePath, const QString& profileId,
                                  const QString& conversationId, const QString& requestId,
                                  bool confirmed)
{
    return sendEnvelope(makeEnvelope("tool.execute",
                                     {{"name", name},
                                      {"parameters", parameters},
                                      {"workspacePath", workspacePath},
                                      {"profileId", profileId},
                                      {"confirmed", confirmed}},
                                     conversationId, requestId));
}

bool BrainConnection::createRosyClips(const QString& source, int clipCount, int clipSeconds,
                                      bool captions, bool semanticRanking,
                                      const QJsonObject& editing,
                                      const QString& brainMode,
                                      const QString& conversationId, const QString& requestId)
{
    return sendEnvelope(makeEnvelope("rosy.create",
                                     {{"source", source},
                                      {"clipCount", clipCount},
                                      {"clipSeconds", clipSeconds},
                                      {"captions", captions},
                                      {"semanticRanking", semanticRanking},
                                      {"editing", editing},
                                      {"brainMode", brainMode}},
                                     conversationId, requestId));
}

bool BrainConnection::previewRosySource(const QString& source, const QString& conversationId,
                                        const QString& requestId)
{
    return sendEnvelope(makeEnvelope(
        "rosy.preview", {{"source", source}}, conversationId, requestId));
}

bool BrainConnection::shutdownBlocking()
{
    if (m_shutdown)
    {
        return m_process->state() == QProcess::NotRunning;
    }
    m_shutdown = true;
    m_retryTimer->stop();

    if (m_socket->state() == QLocalSocket::ConnectedState)
    {
        sendEnvelope(makeEnvelope("shutdown.request", {{"reason", "ui_exit"}}));
        m_socket->flush();
        m_socket->waitForBytesWritten(500);
    }

    bool cleanExit = true;
    if (m_process->state() != QProcess::NotRunning)
    {
        cleanExit = m_process->waitForFinished(2000);
        if (!cleanExit)
        {
            m_process->terminate();
            cleanExit = m_process->waitForFinished(1000);
        }
        if (!cleanExit)
        {
            m_process->kill();
            cleanExit = m_process->waitForFinished(1000);
        }
    }

    m_socket->abort();
    QFile::remove(m_socketPath);
    return cleanExit && m_process->state() == QProcess::NotRunning;
}

bool BrainConnection::isConnected() const
{
    return m_socket->state() == QLocalSocket::ConnectedState;
}

QString BrainConnection::socketPath() const
{
    return m_socketPath;
}

void BrainConnection::attemptConnection()
{
    if (m_shutdown || m_socket->state() == QLocalSocket::ConnectedState ||
        m_socket->state() == QLocalSocket::ConnectingState)
    {
        return;
    }
    if (m_process->state() == QProcess::NotRunning)
    {
        m_retryTimer->stop();
        return;
    }
    m_socket->abort();
    m_socket->connectToServer(m_socketPath, QIODevice::ReadWrite);
}

void BrainConnection::processIncomingData()
{
    const auto incoming = m_socket->readAll();
    traceBoundary(QStringLiteral("ipc.ui.read"),
                  QStringLiteral("received %1 bytes").arg(incoming.size()));
    m_readBuffer += incoming;
    qsizetype newline = -1;
    while ((newline = m_readBuffer.indexOf('\n')) >= 0)
    {
        const auto line = m_readBuffer.first(newline);
        m_readBuffer.remove(0, newline + 1);
        if (line.trimmed().isEmpty())
        {
            continue;
        }

        QJsonParseError error;
        const auto document = QJsonDocument::fromJson(line, &error);
        if (error.error != QJsonParseError::NoError || !document.isObject())
        {
            emit diagnostic(QStringLiteral("Invalid brain event: %1").arg(error.errorString()));
            continue;
        }
        traceBoundary(QStringLiteral("ipc.ui.event"),
                      QStringLiteral("type=%1 messageId=%2")
                          .arg(document.object().value("type").toString(),
                               document.object().value("messageId").toString()));
        emit protocolEvent(document.object());
    }
}

bool BrainConnection::sendEnvelope(const QJsonObject& envelope)
{
    if (m_socket->state() != QLocalSocket::ConnectedState)
    {
        return false;
    }
    auto bytes = QJsonDocument(envelope).toJson(QJsonDocument::Compact);
    bytes.append('\n');
    const auto written = m_socket->write(bytes);
    traceBoundary(QStringLiteral("ipc.ui.send"), QStringLiteral("type=%1 messageId=%2 bytes=%3/%4")
                                                     .arg(envelope.value("type").toString(),
                                                          envelope.value("messageId").toString())
                                                     .arg(written)
                                                     .arg(bytes.size()));
    return written == bytes.size();
}

QJsonObject BrainConnection::makeEnvelope(const QString& type, const QJsonObject& payload,
                                          const QString& conversationId,
                                          const QString& messageId) const
{
    QJsonObject envelope{{"version", 1},
                         {"type", type},
                         {"timestampMs", QDateTime::currentMSecsSinceEpoch()},
                         {"payload", payload}};
    if (!conversationId.isEmpty())
    {
        envelope.insert("conversationId", conversationId);
    }
    if (!messageId.isEmpty())
    {
        envelope.insert("messageId", messageId);
    }
    return envelope;
}

QString BrainConnection::createSocketPath()
{
    auto runtimeRoot = QStandardPaths::writableLocation(QStandardPaths::RuntimeLocation);
    if (runtimeRoot.isEmpty())
    {
        runtimeRoot = QDir::tempPath() +
                      QStringLiteral("/ella-runtime-%1").arg(static_cast<qulonglong>(::getuid()));
    }

    const auto directory = runtimeRoot + QStringLiteral("/ella");
    QDir().mkpath(directory);
    QFile::setPermissions(directory,
                          QFileDevice::ReadOwner | QFileDevice::WriteOwner | QFileDevice::ExeOwner);
    return directory +
           QStringLiteral("/brain-%1.sock").arg(QUuid::createUuid().toString(QUuid::WithoutBraces));
}
