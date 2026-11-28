#include "ModelLibrary.hpp"

#include <QDirIterator>
#include <QFile>
#include <QFileInfo>
#include <QRegularExpression>
#include <QSet>
#include <algorithm>

QStringList defaultModelDirectories()
{
    const auto home = QDir::homePath();
    QStringList roots{QDir::current().filePath("models"),
                      home + "/models",
                      home + "/Models",
                      home + "/.cache/llama.cpp",
                      home + "/.cache/huggingface/hub",
                      home + "/.lmstudio/models"};
    const auto hfCache = qEnvironmentVariable("HF_HUB_CACHE");
    const auto hfHome = qEnvironmentVariable("HF_HOME");
    if (!hfCache.isEmpty())
        roots.append(hfCache);
    if (!hfHome.isEmpty())
        roots.append(hfHome + "/hub");
    return roots;
}

QList<LocalModel> discoverLocalModels(const QStringList& directories)
{
    QList<LocalModel> models;
    QSet<QString> seen;
    // Later split shards are loaded by llama.cpp through the first shard.
    const QRegularExpression shard("-(\\d{5})-of-\\d{5}\\.gguf$",
                                   QRegularExpression::CaseInsensitiveOption);
    for (const auto& directory : directories)
    {
        QDirIterator files(directory, QDir::Files | QDir::Readable, QDirIterator::Subdirectories);
        while (files.hasNext())
        {
            const QFileInfo info(files.next());
            const auto name = info.fileName();
            if (info.suffix().compare("gguf", Qt::CaseInsensitive) != 0 ||
                name.contains("mmproj", Qt::CaseInsensitive))
                continue;
            const auto split = shard.match(name);
            if (split.hasMatch() && split.captured(1) != "00001")
                continue;
            const auto canonical = info.canonicalFilePath();
            if (canonical.isEmpty() || seen.contains(canonical))
                continue;
            QFile file(info.absoluteFilePath());
            if (!file.open(QIODevice::ReadOnly) || file.read(4) != "GGUF")
                continue;
            seen.insert(canonical);
            models.append({info.absoluteFilePath(), info.completeBaseName(), info.size()});
        }
    }
    std::sort(models.begin(), models.end(), [](const auto& a, const auto& b)
              { return a.name.compare(b.name, Qt::CaseInsensitive) < 0; });
    return models;
}
