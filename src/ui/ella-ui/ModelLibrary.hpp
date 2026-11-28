#pragma once

#include <QList>
#include <QStringList>

struct LocalModel
{
    QString path;
    QString name;
    qint64 bytes{};
};

// Keeps the original GGUF path (including cache symlinks) for llama-server.
QList<LocalModel> discoverLocalModels(const QStringList& directories);
QStringList defaultModelDirectories();
