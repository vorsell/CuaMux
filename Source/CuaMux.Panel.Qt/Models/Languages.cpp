#include "Languages.h"
#include <QCoreApplication>
#include <QDir>
#include <QFile>
#include <QJsonDocument>
#include <QRegularExpression>

namespace CuaMux::Panel {
Languages::Languages(const QString& path)
{
    const QDir root(path);
    if (QFileInfo(path).isSymLink()) return;
    auto add=[this](QString id,const QFileInfoList& files) {
        static const QRegularExpression valid(R"(\A[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8})*\z)");
        static const QRegularExpression controls(R"([\x00-\x1F\x7F-\x9F])");
        id=id.toLower();
        if (packs.contains(id) || id.size()>35 || !valid.match(id).hasMatch()) return;
        QJsonObject pack;
        for (const auto& file : files) {
            QFile input(file.absoluteFilePath());
            if (file.size()>1024*1024 || file.isSymLink() || !input.open(QFile::ReadOnly)) continue;
            auto part=QJsonDocument::fromJson(input.read(1024*1024)).object();
            for (auto it=part.constBegin();it!=part.constEnd();++it) {
                auto value=it.value().toString();
                if (pack.contains(it.key()) || it.key().trimmed().isEmpty() || value.trimmed().isEmpty()) continue;
                if (it.key()=="languageName" && (value.size()>64 || controls.match(value).hasMatch())) continue;
                pack.insert(it.key(),value);
            }
        }
        if (!pack.isEmpty()) packs.insert(id,pack);
    };
    auto parts=[](const QDir& folder) {
        return folder.entryInfoList({"*.json"},QDir::Files|QDir::NoSymLinks,QDir::Name);
    };
    for (const auto& file : parts(root)) add(file.completeBaseName(),{file});
    for (const auto& dir : root.entryInfoList(QDir::Dirs|QDir::NoDotAndDotDot|QDir::NoSymLinks,QDir::Name))
        if (!dir.isJunction()) add(dir.fileName(),parts(QDir(dir.absoluteFilePath())));
}

const Languages& Languages::installed()
{
    static const Languages catalog(QCoreApplication::applicationDirPath()+"/Languages");
    return catalog;
}

QStringList Languages::codes() const
{
    auto result=packs.keys();
    for (const QString& code : QStringList{"en","zh"}) if (result.removeOne(code)) result.prepend(code);
    return result;
}

QString Languages::name(const QString& code) const
{
    return packs.value(code.toLower()).value("languageName").toString(code);
}

QString Languages::text(const QString& code, const QString& key) const
{
    return packs.value(code.toLower()).value(key).toString(packs.value("en").value(key).toString(key));
}
} // namespace CuaMux::Panel
