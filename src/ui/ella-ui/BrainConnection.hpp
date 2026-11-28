#pragma once

#include <QByteArray>
#include <QJsonObject>
#include <QObject>
#include <QString>

class QLocalSocket;
class QProcess;
class QTimer;

class BrainConnection final : public QObject
{
    Q_OBJECT

  public:
    explicit BrainConnection(QString brainProgram, QObject* parent = nullptr);
    ~BrainConnection() override;

    void start();
    bool restart();
    bool sendChat(const QString& text, const QString& brainMode, const QString& profileId,
                  bool localOnly, bool adultRoleplayEnabled, const QString& conversationId,
                  const QString& messageId, const QString& workspaceId = {});
    bool requestLibrary();
    bool openConversation(const QString& conversationId);
    bool renameConversation(const QString& conversationId, const QString& title);
    bool deleteConversation(const QString& conversationId);
    bool moveConversation(const QString& conversationId, const QString& workspaceId);
    bool addWorkspace(const QString& path, const QString& name = {});
    bool requestSkills();
    bool requestMemories();
    bool addMemory(const QString& content, const QString& projectPath, bool localOnly);
    bool deleteMemory(qint64 id);
    bool startVoiceCapture(bool continuous = false);
    bool stopVoiceCapture();
    bool requestTool(const QString& name, const QJsonObject& parameters,
                     const QString& workspacePath, const QString& profileId,
                     const QString& conversationId, const QString& requestId,
                     bool confirmed = false);
    bool createRosyClips(const QString& source, int clipCount, int clipSeconds, bool captions,
                         bool semanticRanking, const QJsonObject& editing,
                         const QString& brainMode,
                         const QString& conversationId, const QString& requestId);
    bool previewRosySource(const QString& source, const QString& conversationId,
                           const QString& requestId);
    bool shutdownBlocking();
    [[nodiscard]] bool isConnected() const;
    [[nodiscard]] QString socketPath() const;

  signals:
    void connectedChanged(bool connected);
    void protocolEvent(const QJsonObject& event);
    void diagnostic(const QString& message);

  private:
    void attemptConnection();
    void processIncomingData();
    bool sendEnvelope(const QJsonObject& envelope);
    QJsonObject makeEnvelope(const QString& type, const QJsonObject& payload = {},
                             const QString& conversationId = {},
                             const QString& messageId = {}) const;
    static QString createSocketPath();

    QString m_brainProgram;
    QString m_socketPath;
    QString m_authenticationToken;
    QProcess* m_process{};
    QLocalSocket* m_socket{};
    QTimer* m_retryTimer{};
    QByteArray m_readBuffer;
    bool m_started{};
    bool m_shutdown{};
};
