#include "DesktopIntegration.hpp"

#include <QDesktopServices>
#include <QDir>
#include <QFileInfo>
#include <QProcess>
#include <QStandardPaths>
#include <QUrl>

namespace
{
QString executableFromEnvironment(const char* variable)
{
    const auto configured = qEnvironmentVariable(variable).trimmed();
    if (configured.isEmpty())
        return {};
    const QFileInfo info(configured);
    if (info.isAbsolute())
        return info.isExecutable() ? info.absoluteFilePath() : QString{};
    return QStandardPaths::findExecutable(configured);
}

QString firstExecutable(const QStringList& candidates)
{
    for (const auto& candidate : candidates)
    {
        const auto executable = QStandardPaths::findExecutable(candidate);
        if (!executable.isEmpty())
            return executable;
    }
    return {};
}

bool launch(const QString& executable, const QStringList& arguments)
{
    return !executable.isEmpty() && QProcess::startDetached(executable, arguments);
}
}

bool DesktopIntegration::playVideo(const QString& path)
{
    const QFileInfo clip(path);
    if (!clip.exists() || !clip.isFile())
        return false;

    auto player = executableFromEnvironment("ELLA_VIDEO_PLAYER");
    if (player.isEmpty())
    {
        player = firstExecutable({QStringLiteral("mpv"), QStringLiteral("celluloid"),
                                  QStringLiteral("vlc"), QStringLiteral("haruna"),
                                  QStringLiteral("smplayer"), QStringLiteral("parole")});
    }
    QStringList playerArguments;
    if (QFileInfo(player).baseName().startsWith(QStringLiteral("mpv"), Qt::CaseInsensitive))
    {
        playerArguments << QStringLiteral("--no-terminal")
                        << QStringLiteral("--keep-open=no")
                        << QStringLiteral("--force-window=yes");
    }
    playerArguments << clip.absoluteFilePath();
    if (launch(player, playerArguments))
        return true;
    return QDesktopServices::openUrl(QUrl::fromLocalFile(clip.absoluteFilePath()));
}

bool DesktopIntegration::openFolder(const QString& path)
{
    const QFileInfo target(path);
    if (!target.exists() || !target.isDir())
        return false;
    const auto folderPath = target.absoluteFilePath();

    auto manager = executableFromEnvironment("ELLA_FILE_MANAGER");
    if (manager.isEmpty())
    {
        manager = firstExecutable({QStringLiteral("dolphin"), QStringLiteral("thunar"),
                                   QStringLiteral("nautilus"), QStringLiteral("nemo"),
                                   QStringLiteral("pcmanfm-qt"), QStringLiteral("pcmanfm"),
                                   QStringLiteral("cosmic-files")});
    }
    if (launch(manager, {folderPath}))
        return true;
    return QDesktopServices::openUrl(QUrl::fromLocalFile(folderPath));
}

bool DesktopIntegration::showFile(const QString& path)
{
    const QFileInfo file(path);
    return file.exists() && openFolder(file.absolutePath());
}
