#include "PanelWire.h"
#include <QApplication>
#include <QFile>
#include <QJsonArray>
#include <QJsonDocument>
#include <QSet>
#include <iostream>

using namespace CuaMux::Panel;
void testSessionView();
void testEditors(const QString& file);
void testVisible(const QString& file);
void testLayout(const QJsonObject& sample, const QString& folder);

namespace {
const Scope lab{"lab", "g1"};

void check(bool condition, const char* problem)
{
    if (!condition) throw std::runtime_error(problem);
}

void selfTest()
{
    // Construct independently of the C# writer, including a number that cannot round-trip through double.
    const Message notice{Kind::Action, "r1", {{"action", "notification"}, {"notice", qint64(9007199254740993LL)}}};
    const auto bytes = encode(notice, lab);
    const auto copy = decode(Kind::Action, bytes, lab);
    check(copy.id == notice.id && copy.body.value("notice").toInteger() == 9007199254740993LL, "lost precision");
    for (qsizetype length = 0; length < bytes.size(); ++length) {
        try { decode(Kind::Action, QByteArrayView(bytes).first(length), lab); }
        catch (const ProtocolError&) { continue; }
        throw std::runtime_error("accepted incomplete request");
    }
    try { encode({Kind::Action, "r1", {{"action", "grant"}}}, lab); }
    catch (const ProtocolError&) { return; }
    throw std::runtime_error("encoded an incomplete grant");
}

Kind parseKind(const QString& text)
{
    if (text == "state") return Kind::State;
    if (text == "hello") return Kind::Hello;
    if (text == "welcome") return Kind::Welcome;
    if (text == "action") return Kind::Action;
    if (text == "receipt") return Kind::Receipt;
    throw std::runtime_error("unknown fixture kind");
}

void exchange(const QString& input, const QString& output)
{
    QFile source(input);
    check(source.open(QIODevice::ReadOnly), "fixture open failed");
    const auto samples = QJsonDocument::fromJson(source.readAll()).array();
    check(!samples.isEmpty(), "empty fixtures");
    QSet<QString> seen;
    QJsonObject replies;
    for (const auto& value : samples) {
        const auto row = value.toObject();
        const auto name = row.value("Name").toString();
        check(!name.isEmpty() && !seen.contains(name) && row.value("Accepted").isBool(), "invalid fixture");
        seen.insert(name);
        const bool accepted = row.value("Accepted").toBool();
        const auto kind = parseKind(row.value("Kind").toString());
        const auto raw = QByteArray::fromBase64Encoding(row.value("Packet").toString().toLatin1(),
                                                        QByteArray::AbortOnBase64DecodingErrors);
        check(bool(raw), "invalid base64");
        try {
            const auto message = decode(kind, raw.decoded, lab, "r1");
            if (!accepted) throw std::runtime_error("unexpected acceptance: " + name.toStdString());
            replies.insert(name, QString::fromLatin1(encode(message, lab).toBase64()));
        } catch (const ProtocolError& e) {
            if (accepted) throw std::runtime_error(name.toStdString() + ": " + e.what());
        }
    }
    QFile target(output);
    const auto bytes = QJsonDocument(replies).toJson(QJsonDocument::Compact);
    check(target.open(QIODevice::WriteOnly | QIODevice::Truncate) && target.write(bytes) == bytes.size() &&
          target.flush(), "write failed");
    std::cout << "PASS native codec: " << replies.size() << " encoded, "
              << samples.size() - replies.size() << " rejected\n";
}
} // namespace

int main(int argc, char** argv)
{
    try {
        if (argc == 4 && QByteArrayView(argv[1]) == "--layout") {
            QApplication app(argc,argv);
            QFile fixture(app.arguments().at(2));
            check(fixture.open(QFile::ReadOnly),"layout fixture");
            const auto sample=QJsonDocument::fromJson(fixture.readAll()).object();
            check(sample["settings"].isObject() && sample["groups"].isObject(),"invalid layout fixture");
            testLayout(sample,app.arguments().at(3));
            return 0;
        }
        if (argc == 3 && QByteArrayView(argv[1]) == "--visible") {
            QApplication app(argc,argv);
            app.setQuitOnLastWindowClosed(false);
            testVisible(app.arguments().at(2));
            return 0;
        }
        if (argc == 3 && QByteArrayView(argv[1]) == "--editors") {
            QApplication app(argc,argv);
            testEditors(app.arguments().at(2));
            return 0;
        }
        if (argc == 2 && QByteArrayView(argv[1]) == "--smoke") {
            QApplication app(argc, argv);
            testSessionView();
#ifdef Q_OS_WIN
            check(app.platformName() == "windows", "expected Windows platform plugin");
#endif
            selfTest();
            std::cout << "PASS Qt Widgets startup (" << app.platformName().toStdString() << ")\n";
            return 0;
        }
        QCoreApplication app(argc, argv);
        const auto args = app.arguments();
        selfTest();
        if (args.size() == 2 && args.at(1) == "--self-test") return 0;
        check(args.size() == 4 && args.at(1) == "--exchange", "use --exchange input output, --self-test or --smoke");
        exchange(args.at(2), args.at(3));
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "FAIL " << error.what() << '\n';
        return 1;
    }
}
