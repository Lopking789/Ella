#include "MainWindow.hpp"

#include <QApplication>
#include <QCommandLineOption>
#include <QCommandLineParser>
#include <QCoreApplication>
#include <QDir>
#include <QFileInfo>
#include <QIcon>
#include <QString>

int main(int argc, char* argv[])
{
    QApplication application(argc, argv);
    QCoreApplication::setApplicationName(QStringLiteral("Ella"));
    QCoreApplication::setApplicationVersion(QStringLiteral("0.1.0"));
    QCoreApplication::setOrganizationName(QStringLiteral("Ella"));
    QApplication::setDesktopFileName(QStringLiteral("io.ella.Assistant"));
    QApplication::setWindowIcon(QIcon::fromTheme(QStringLiteral("io.ella.Assistant")));

    const auto buildBrain = QStringLiteral(ELLA_BUILD_BRAIN_PATH);
    const auto installedBrain =
        QDir(QCoreApplication::applicationDirPath())
            .absoluteFilePath(QStringLiteral("../%1/ella/brain/Ella.Brain")
                                  .arg(QStringLiteral(ELLA_INSTALL_LIBDIR)));
    const auto defaultBrain = QFileInfo::exists(installedBrain)
                                  ? QDir::cleanPath(installedBrain)
                                  : buildBrain;

    QCommandLineParser parser;
    parser.setApplicationDescription(QStringLiteral("Ella native Linux AI assistant"));
    parser.addHelpOption();
    parser.addVersionOption();
    const QCommandLineOption brainOption(QStringList{QStringLiteral("brain")},
                                         QStringLiteral("Path to the Ella.Brain executable."),
                                         QStringLiteral("path"), defaultBrain);
    const QCommandLineOption smokeOption(
        QStringList{QStringLiteral("smoke-test")},
        QStringLiteral("Run a headless end-to-end streaming test and exit."));
    parser.addOption(brainOption);
    parser.addOption(smokeOption);
    parser.process(application);

    const bool smokeTest = parser.isSet(smokeOption);
    MainWindow window(parser.value(brainOption), !smokeTest);
    if (smokeTest)
    {
        window.startSmokeTest();
    }
    else
    {
        window.show();
    }

    const auto applicationResult = application.exec();
    const auto streamSucceeded = !smokeTest || window.smokeSucceeded();
    const auto cleanShutdown = window.shutdownBrain();
    if (smokeTest && (!streamSucceeded || !cleanShutdown))
    {
        return 1;
    }
    return applicationResult;
}
