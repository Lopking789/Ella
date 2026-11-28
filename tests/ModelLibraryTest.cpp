#include "ModelLibrary.hpp"
#include <QCoreApplication>
#include <QDir>
#include <QFile>
#include <QTemporaryDir>
#include <iostream>

int main(int argc, char** argv)
{
    QCoreApplication app(argc, argv);
    QTemporaryDir root;
    if (!root.isValid())
        return 1;
    QDir directory(root.path());
    directory.mkpath("snapshots/revision");
    auto write = [&](const QString& name, const QByteArray& contents)
    {
        QFile file(directory.filePath(name));
        return file.open(QIODevice::WriteOnly) && file.write(contents) == contents.size();
    };
    if (!write("chat.gguf", "GGUFtest") || !write("mmproj-vision.gguf", "GGUFtest") ||
        !write("incomplete.gguf", "invalid") || !write("UPPER.GGUF", "GGUFtest") ||
        !write("split-00001-of-00002.gguf", "GGUFtest") ||
        !write("split-00002-of-00002.gguf", "GGUFtest") ||
        !QFile::link(directory.filePath("chat.gguf"),
                     directory.filePath("snapshots/revision/chat.gguf")))
        return 1;
    const auto models = discoverLocalModels({root.path(), root.path(), root.path() + "/missing"});
    if (models.size() != 3)
    {
        std::cerr << "Discovery, filtering or deduplication failed\n";
        return 1;
    }
    const auto cacheModels = discoverLocalModels({directory.filePath("snapshots")});
    if (cacheModels.size() != 1 || !cacheModels[0].path.endsWith("snapshots/revision/chat.gguf"))
    {
        std::cerr << "Cache symlink path was not preserved\n";
        return 1;
    }
    std::cout
        << "GGUF discovery, cache symlinks, deduplication, projector/shard filtering passed\n";
    return 0;
}
