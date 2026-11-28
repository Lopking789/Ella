#pragma once

#include <QJsonObject>
#include <QJsonArray>
#include <QMainWindow>
#include <QString>
#include <QStringList>

#include "PresentationState.hpp"

class BrainConnection;
class GlobalShortcutPortal;
class AnimatedDrawer;
class ConversationView;
class EllaCoreWidget;
class StatusPill;
class QColor;
class QComboBox;
class QCheckBox;
class QDialog;
class QEvent;
class QLabel;
class QLineEdit;
class QListWidget;
class QMovie;
class QNetworkAccessManager;
class QPlainTextEdit;
class QProgressBar;
class QPushButton;
class QSpinBox;
class QTextBrowser;
class QSystemTrayIcon;
class QTimer;
class QToolButton;

class MainWindow final : public QMainWindow
{
    Q_OBJECT

  public:
    explicit MainWindow(const QString& brainProgram, bool enableTray, QWidget* parent = nullptr);
    ~MainWindow() override;

    void startSmokeTest();
    [[nodiscard]] bool smokeSucceeded() const;
    bool shutdownBrain();

  protected:
    void resizeEvent(QResizeEvent* event) override;
    bool eventFilter(QObject* watched, QEvent* event) override;

  private:
    void buildInterface();
    QWidget* buildStatusPanel();
    QWidget* buildConversationPanel();
    QWidget* buildActivityPanel();
    void applyTheme();
    void configureTray(bool enableTray);
    void setPresentationState(PresentationState state, const QString& friendlyActivity = {});
    void setConversationActive(bool active);
    void toggleLeftDrawer();
    void toggleRightDrawer();
    void showDeveloperPanel();
    void appendDiagnostic(const QString& text);
    void startNewConversation();
    void stopGeneration();
    void configurePreviewCapture();
    [[nodiscard]] QString selectedBrainMode() const;
    [[nodiscard]] int findBrainMode(const QString& mode) const;
    void submitMessage();
    void handleProtocolEvent(const QJsonObject& event);
    void updateModePresentation();
    void appendSpeaker(const QString& speaker, const QColor& color);
    void appendDelta(const QString& text);
    void showSettings();
    void showRosyStudio();
    void hideRosyStudioToBackground();
    void updateRosyBackgroundIndicator(bool inBackground);
    void requestRosyPreview();
    void showMemory();
    void showSkills();
    void refreshLibrary(const QJsonObject& payload);
    void openConversation(const QString& conversationId);
    void refreshConversationList();
    void startRosyJob();
    void showRosyClipPreview(int row);
    void handleRosyEvent(
        const QString& type, const QJsonObject& payload, const QString& conversationId);
    void showModelLibrary();
    void refreshModels();
    void useLocalModel(const QString& path);
    void chooseWorkspace();
    void runTool(const QString& name, const QJsonObject& parameters = {}, bool confirmed = false,
                 const QString& requestId = {});
    void handleToolResult(const QJsonObject& payload);
    void beginContinuousListening();

    BrainConnection* m_brain{};
    ConversationView* m_conversation{};
    QPlainTextEdit* m_input{};
    QWidget* m_composer{};
    QPushButton* m_sendButton{};
    QPushButton* m_stopButton{};
    QPushButton* m_micButton{};
    StatusPill* m_connectionLabel{};
    StatusPill* m_taskStateLabel{};
    QLabel* m_activeBrainLabel{};
    QLabel* m_privacyLabel{};
    QLabel* m_scopeLabel{};
    QLabel* m_modelLabel{};
    QLabel* m_librarySummary{};
    QListWidget* m_modelList{};
    bool m_scanningModels{};
    QLabel* m_toolActivity{};
    QLabel* m_runtimeTelemetry{};
    QLabel* m_voiceTelemetry{};
    QLabel* m_systemUsageLabel{};
    QTextBrowser* m_diagnosticLog{};
    EllaCoreWidget* m_ellaCore{};
    AnimatedDrawer* m_leftDrawer{};
    AnimatedDrawer* m_rightDrawer{};
    QWidget* m_heroArea{};
    QLabel* m_greetingLabel{};
    QLabel* m_stateCaption{};
    QDialog* m_developerPanel{};
    QCheckBox* m_naturalnessDebugCheck{};
    QLabel* m_naturalnessMetrics{};
    QDialog* m_rosyDialog{};
    QToolButton* m_rosyDockButton{};
    QLineEdit* m_rosySource{};
    QSpinBox* m_rosyClipCount{};
    QSpinBox* m_rosyClipSeconds{};
    QCheckBox* m_rosyCaptions{};
    QCheckBox* m_rosySemanticRanking{};
    QComboBox* m_rosyPreset{};
    QComboBox* m_rosyCaptionStyle{};
    QComboBox* m_rosyCaptionAnimation{};
    QComboBox* m_rosyCaptionHighlight{};
    QComboBox* m_rosyCaptionPosition{};
    QComboBox* m_rosyCaptionWords{};
    QComboBox* m_rosyFillerCleanup{};
    QComboBox* m_rosyZoomPreset{};
    QComboBox* m_rosyFramingMode{};
    QCheckBox* m_rosySmartReframe{};
    QCheckBox* m_rosyRemoveDeadAir{};
    QCheckBox* m_rosyKeywordEmphasis{};
    QProgressBar* m_rosyProgress{};
    QLabel* m_rosyStatus{};
    QLabel* m_rosyThumbnail{};
    QLabel* m_rosyPreviewTitle{};
    QLabel* m_rosyPreviewDetails{};
    QLabel* m_rosyEditedPreview{};
    QMovie* m_rosyPreviewMovie{};
    QListWidget* m_rosyResults{};
    QPushButton* m_rosyGenerate{};
    QPushButton* m_rosyOpenFolder{};
    QString m_rosyRequestId;
    QString m_rosyPreviewRequestId;
    QTimer* m_rosyPreviewTimer{};
    QNetworkAccessManager* m_network{};
    QListWidget* m_projectFiles{};
    QListWidget* m_conversationList{};
    QListWidget* m_workspaceList{};
    QListWidget* m_memoryList{};
    QListWidget* m_skillsList{};
    QLineEdit* m_conversationSearch{};
    QDialog* m_memoryDialog{};
    QDialog* m_skillsDialog{};
    QComboBox* m_modeCombo{};
    QComboBox* m_profileCombo{};
    QCheckBox* m_localOnlyCheck{};
    QSystemTrayIcon* m_tray{};
    QSystemTrayIcon* m_rosyTray{};
    GlobalShortcutPortal* m_globalShortcut{};
    QString m_conversationId;
    QString m_activeMessageId;
    QString m_currentResponseText;
    QString m_workspacePath;
    QString m_workspaceId;
    QJsonArray m_conversationSummaries;
    QJsonArray m_workspaceSummaries;
    QJsonObject m_lastNaturalnessMetrics;
    QStringList m_diagnosticEntries;
    bool m_smokeMode{};
    bool m_smokeStreamStarted{};
    bool m_smokeReceivedDelta{};
    bool m_smokeFinished{};
    QStringList m_smokePrompts;
    bool m_reviewAvailable{};
    bool m_localAvailable{};
    bool m_voiceAvailable{};
    bool m_voiceCapturing{};
    bool m_voiceTurn{};
    bool m_ttsAvailable{};
    bool m_rosyAvailable{};
    bool m_rosyCaptionsAvailable{};
    bool m_rosyYouTubeAvailable{};
    bool m_continuousVoice{};
    bool m_adultRoleplayEnabled{};
    bool m_conversationActive{};
    PresentationState m_presentationState{PresentationState::Offline};
    qint64 m_cpuSampleTicks{};
    qint64 m_cpuSampleMs{};
};
