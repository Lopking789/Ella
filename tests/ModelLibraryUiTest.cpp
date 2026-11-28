#include "MainWindow.hpp"
#include "BrainConnection.hpp"
#include "DesktopIntegration.hpp"
#include "EllaCoreWidget.hpp"
#include "UiComponents.hpp"
#include <QApplication>
#include <QComboBox>
#include <QDialog>
#include <QDir>
#include <QFile>
#include <QLabel>
#include <QListWidget>
#include <QPlainTextEdit>
#include <QPushButton>
#include <QSettings>
#include <QScrollBar>
#include <QTemporaryDir>
#include <QTest>
#include <QTextBrowser>
#include <QTextCursor>
#include <QTimer>
#include <QToolButton>
#include <cstdio>

int main(int argc, char** argv)
{
    QApplication app(argc, argv);
    QCoreApplication::setOrganizationName("EllaTests");
    QCoreApplication::setApplicationName("ModelLibrary");
    QTemporaryDir temp;
    if (!temp.isValid())
        return 1;
    QSettings::setDefaultFormat(QSettings::IniFormat);
    QSettings::setPath(QSettings::IniFormat, QSettings::UserScope, temp.path());
    QSettings settings;
    settings.setValue("local/modelDirectories", QStringList{temp.path()});
    settings.setValue("privacy/adultRoleplayEnabled", true);
    settings.setValue("brain/selectedMode", "LOCAL — ADULT ROLEPLAY");
    qputenv("ELLA_BRAIN_BACKEND", "mock");
    qputenv("ELLA_DATA_DIR", temp.path().toUtf8());
    qputenv("ELLA_VIDEO_PLAYER", "/usr/bin/true");
    qputenv("ELLA_FILE_MANAGER", "/usr/bin/true");
    qunsetenv("ELLA_LOCAL_MODEL");
    qunsetenv("ELLA_LLAMA_ENDPOINT");
    const auto path = temp.path() + "/Ella-fixture.gguf";
    QFile fixture(path);
    if (!fixture.open(QIODevice::WriteOnly) || fixture.write("GGUFtest") != 8)
        return 1;
    fixture.close();
    const auto clipsDirectory = temp.path() + "/clips";
    if (!QDir().mkpath(clipsDirectory))
        return 1;
    const auto clipPath = clipsDirectory + "/clip.mp4";
    QFile clip(clipPath);
    if (!clip.open(QIODevice::WriteOnly) || clip.write("clip") != 4)
        return 1;
    clip.close();
    if (!DesktopIntegration::playVideo(clipPath) ||
        !DesktopIntegration::openFolder(clipsDirectory) ||
        !DesktopIntegration::showFile(clipPath))
        return 1;
    MainWindow window(QStringLiteral(ELLA_BUILD_BRAIN_PATH), false);
    window.show();
    auto* conversation = window.findChild<QTextBrowser*>("conversationView");
    if (!conversation || conversation->openLinks() || conversation->openExternalLinks())
        return 1;
    ConversationView streamView;
    streamView.resize(360, 120);
    streamView.show();
    for (int index = 0; index < 60; ++index)
    {
        streamView.appendSpeaker("Ella", Qt::white);
        streamView.appendStreamText("A line of response text for scroll testing.");
    }
    auto* streamScroll = streamView.verticalScrollBar();
    streamScroll->setValue(0);
    QTextCursor selection(streamView.document());
    selection.movePosition(QTextCursor::Start);
    selection.movePosition(QTextCursor::NextCharacter, QTextCursor::KeepAnchor, 4);
    streamView.setTextCursor(selection);
    const auto selectedText = streamView.textCursor().selectedText();
    streamView.appendSpeaker("Ella", Qt::white);
    streamView.appendStreamText("The newest response.");
    if (streamScroll->value() != 0 || streamView.textCursor().selectedText() != selectedText)
        return 1;
    streamScroll->setValue(streamScroll->maximum());
    streamView.appendStreamText(" Follow this text.");
    if (streamScroll->value() != streamScroll->maximum())
        return 1;
    streamView.close();
    auto waitFor = [](auto condition)
    {
        for (int i = 0; i < 200; ++i)
        {
            if (condition())
                return true;
            QTest::qWait(50);
        }
        return false;
    };
    auto* send = window.findChild<QPushButton*>("sendButton");
    if (!send || !waitFor([&] { return send->isEnabled(); }))
        return 1;
    auto* brainMode = window.findChild<QComboBox*>("brainMode");
    auto* profile = window.findChild<QComboBox*>("profileSelector");
    auto* newConversation = window.findChild<QPushButton*>("newConversation");
    if (!brainMode || !profile || !newConversation ||
        brainMode->currentData().toString() != "LOCAL — ADULT ROLEPLAY" ||
        !waitFor([&] { return profile->currentData().toString() == "companion"; }))
        return 1;
    const auto drawers = window.findChildren<AnimatedDrawer*>();
    const auto drawerToggles = window.findChildren<QToolButton*>("drawerToggle");
    if (drawers.size() != 2 || drawerToggles.size() != 2)
        return 1;
    drawerToggles[0]->click();
    if (!waitFor([&] { return drawers[0]->maximumWidth() > 200; }))
        return 1;
    drawerToggles[0]->click();
    if (!waitFor([&] { return drawers[0]->maximumWidth() == 0; }))
        return 1;
    drawerToggles[1]->click();
    if (!waitFor([&] { return drawers[1]->maximumWidth() > 200; }))
        return 1;
    drawerToggles[1]->click();
    newConversation->click();
    if (brainMode->currentData().toString() != "LOCAL — ADULT ROLEPLAY")
        return 1;
    auto* rosyLauncher = window.findChild<QPushButton*>("rosyLauncher");
    auto* rosyDockButton = window.findChild<QToolButton*>("rosyDockButton");
    if (!rosyLauncher || !rosyDockButton || rosyDockButton->isVisible())
        return 1;
    rosyLauncher->click();
    auto* rosyDialog = window.findChild<QDialog*>("rosyStudio");
    if (!rosyDialog || !waitFor([&] { return rosyDialog->isVisible(); }) ||
        rosyDialog->width() > 820 || rosyDialog->height() > 760)
        return 1;
    if (!qEnvironmentVariableIsEmpty("ELLA_ROSY_SCREENSHOT"))
        rosyDialog->grab().save(qEnvironmentVariable("ELLA_ROSY_SCREENSHOT"));
    auto* rosyBackground = rosyDialog->findChild<QToolButton*>("rosyBackgroundButton");
    if (!rosyBackground)
        return 1;
    rosyBackground->click();
    if (!waitFor([&] { return !rosyDialog->isVisible() && rosyDockButton->isVisible(); }))
        return 1;
    rosyDockButton->click();
    if (!waitFor([&] { return rosyDialog->isVisible() && !rosyDockButton->isVisible(); }))
        return 1;
    rosyBackground->click();
    brainMode->setCurrentText("LOCAL");
    auto* ellaCore = window.findChild<EllaCoreWidget*>("ellaCore");
    if (!ellaCore || !ellaCore->isVisible())
        return 1;
    ellaCore->setPresentationState(PresentationState::Listening);
    QTest::qWait(120);
    if (!ellaCore->isVisible() || ellaCore->presentationState() != PresentationState::Listening)
        return 1;
    if (!qEnvironmentVariableIsEmpty("ELLA_VOICE_SCREENSHOT"))
        window.grab().save(qEnvironmentVariable("ELLA_VOICE_SCREENSHOT"));
    ellaCore->setPresentationState(PresentationState::Idle);
    bool selected = false;
    bool captured = false;
    QTimer selector;
    QObject::connect(&selector, &QTimer::timeout, &window,
                     [&]
                     {
                         auto* dialog = window.findChild<QDialog*>("modelLibraryDialog");
                         if (!dialog)
                             return;
                         auto* list = dialog->findChild<QListWidget*>("localModelList");
                         if (!list || list->count() == 0)
                             return;
                         if (!captured && !qEnvironmentVariableIsEmpty("ELLA_LIBRARY_SCREENSHOT"))
                         {
                             dialog->grab().save(qEnvironmentVariable("ELLA_LIBRARY_SCREENSHOT"));
                             captured = true;
                         }
                         for (int i = 0; i < list->count(); ++i)
                         {
                             if (list->item(i)->data(Qt::UserRole).toString() != path)
                                 continue;
                             list->setCurrentRow(i);
                             selected = true;
                             selector.stop();
                             dialog->findChild<QPushButton*>("libraryButton")->click();
                             return;
                         }
                     });
    selector.start(50);
    QTimer deadline;
    deadline.setSingleShot(true);
    QObject::connect(&deadline, &QTimer::timeout, &window,
                     [&]
                     {
                         if (auto* dialog = window.findChild<QDialog*>("modelLibraryDialog"))
                             dialog->reject();
                     });
    deadline.start(10000);
    window.findChild<QPushButton*>("openModelLibrary")->click();
    if (!selected || qEnvironmentVariable("ELLA_LOCAL_MODEL") != path ||
        QSettings().value("local/modelPath").toString() != path ||
        brainMode->currentText() != "LOCAL")
        return 1;
    if (!waitFor([&] { return send->isEnabled(); }))
        return 1;
    window.findChild<QPlainTextEdit*>()->setPlainText("Local library switching test");
    send->click();
    if (!waitFor([&] { return send->isEnabled(); }))
        return 1;
    if (!window.findChild<QTextBrowser*>()->toPlainText().contains("active display mode is LOCAL"))
        return 1;
    // The completed turn must not prevent a second model selection/restart.
    selected = false;
    selector.start(50);
    deadline.start(10000);
    window.findChild<QPushButton*>("openModelLibrary")->click();
    if (!selected || !waitFor([&] { return send->isEnabled(); }))
        return 1;
    auto* brain = window.findChild<BrainConnection*>();
    auto* conversationList = window.findChild<QListWidget*>("conversationList");
    auto* composer = window.findChild<QPlainTextEdit*>();
    if (!brain || !conversationList || !composer)
    {
        std::fprintf(stderr, "Missing UI test controls\n");
        return 1;
    }
    newConversation->click();
    brainMode->setCurrentText("SOL");
    composer->setPlainText("Cloud conversation restoration test");
    send->click();
    if (!waitFor([&] { return send->isEnabled(); }))
    {
        std::fprintf(stderr, "Cloud response did not finish\n");
        return 1;
    }
    brain->requestLibrary();
    if (!waitFor([&] { return conversationList->count() >= 2; }))
    {
        std::fprintf(stderr, "Cloud conversation did not enter the library\n");
        return 1;
    }
    QString cloudConversationId;
    for (int index = 0; index < conversationList->count(); ++index)
    {
        auto* item = conversationList->item(index);
        if (item->toolTip() == "SOL")
            cloudConversationId = item->data(Qt::UserRole).toString();
    }
    if (cloudConversationId.isEmpty())
    {
        std::fprintf(stderr, "No SOL conversation in the library\n");
        return 1;
    }
    newConversation->click();
    brainMode->setCurrentText("LOCAL — ADULT ROLEPLAY");
    composer->setPlainText("Private conversation restoration test");
    send->click();
    if (!waitFor([&] { return send->isEnabled(); }))
    {
        std::fprintf(stderr, "Private conversation did not finish\n");
        return 1;
    }
    brain->requestLibrary();
    QString privateConversationId;
    if (!waitFor([&]
        {
            for (int index = 0; index < conversationList->count(); ++index)
            {
                auto* item = conversationList->item(index);
                if (item->toolTip() == "Local-only conversation" &&
                    item->data(Qt::UserRole).toString() != cloudConversationId)
                    privateConversationId = item->data(Qt::UserRole).toString();
            }
            return !privateConversationId.isEmpty();
        }) || !brain->openConversation(privateConversationId) ||
        !waitFor([&] { return !brainMode->isEnabled(); }))
    {
        std::fprintf(stderr, "Private conversation did not restore its lock\n");
        return 1;
    }
    drawerToggles[0]->click();
    if (!waitFor([&] { return drawers[0]->maximumWidth() > 200; }))
        return 1;
    QListWidgetItem* cloudItem = nullptr;
    for (int index = 0; index < conversationList->count(); ++index)
    {
        auto* item = conversationList->item(index);
        if (item->data(Qt::UserRole).toString() == cloudConversationId)
            cloudItem = item;
    }
    if (!cloudItem)
        return 1;
    conversationList->setCurrentItem(cloudItem);
    conversationList->setFocus();
    QTest::keyClick(conversationList, Qt::Key_Return);
    if (!waitFor([&] { return brainMode->currentText() == "SOL" && brainMode->isEnabled(); }))
    {
        std::fprintf(stderr, "Cloud conversation restored wrong mode\n");
        return 1;
    }
    return window.shutdownBrain() ? 0 : 1;
}
