#include "Checks.h"
#include <QJsonArray>
#include <QRegularExpression>
#include <QSet>

namespace CuaMux::Panel::Detail {

void checkId(const QString& id)
{
    static const QRegularExpression pattern(R"(\A[A-Za-z0-9_-]{1,64}\z)");
    require(pattern.match(id).hasMatch(), "INVALID_ID");
}

namespace {
bool present(const QJsonValue& v) { return !v.isUndefined() && !v.isNull(); }

void limit(const QJsonValue& v, int maximum)
{
    if (present(v)) require(v.toInt() >= 1 && v.toInt() <= maximum);
}

void checkGrant(const QJsonObject& body, bool grant)
{
    const auto selection = body.value("selection");
    if (present(selection)) {
        const auto scopes = selection["scopes"].toArray();
        require(grant && body.value("groupVersion").toInt() > 0 && !present(body.value("rights")) &&
                !scopes.isEmpty() && scopes.size() <= 64);
        for (const QJsonValue scope : scopes) {
            limit(scope["seconds"], 2592000);
            if (scope["keep"].toBool())
                require(selection["adjust"].toBool() && !present(scope["session"]) && !present(scope["seconds"]));
        }
    } else if (grant) {
        static const QSet<QString> allowed = {"Read", "Sessions", "Runtime", "Review", "Stop", "Resume", "Gui"};
        const auto rights = body.value("rights").toArray();
        require(!rights.isEmpty() && rights.size() <= allowed.size());
        QSet<QString> seen;
        for (const auto& entry : rights) {
            auto right = entry.toString();
            require(allowed.contains(right) && !seen.contains(right));
            seen.insert(right);
        }
    }
}
} // namespace

// Mirrors PanelCommand.Validate only. Authorization and version conflicts belong to the Manager.
void checkCommand(const QJsonObject& b)
{
    const auto action = b.value("action").toString();
    const auto id = b.value("id");
    if (present(id)) checkId(id.toString());
    if (present(b.value("session"))) checkId(b.value("session").toString());
    limit(b.value("seconds"), 2592000);
    limit(b.value("operations"), 100000);
    static const QSet<QString> versioned = {"approve", "deny", "revoke", "unassign", "grant", "stopAssist"};
    if (versioned.contains(action)) require(present(id) && b.value("version").toInt(-1) >= 0);
    require(present(b.value("groups")) == (action == "saveGroups" || action == "previewGroups"));
    if (present(b.value("expand"))) require(action == "saveGroups" && b.value("expand").toArray().size() <= 512);
    checkGrant(b, action == "grant");
    if (action == "previewSound") {
        static const QSet<QString> cues = {"notification", "emergencyStop", "resume", "warning"};
        require(cues.contains(id.toString()), "INVALID_CUE");
    }
    if (action == "preferences") {
        static const QRegularExpression pattern(R"(\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*\z)");
        const auto language = b.value("language").toString();
        const auto theme = b.value("theme").toString();
        require(language.size() <= 35 && pattern.match(language).hasMatch());
        require(theme == "system" || theme == "light" || theme == "dark");
    }
    if (action == "release") require(present(b.value("session")));
    if (action == "plan" || action == "idle") require(present(b.value("seconds")));
    if (action == "recover" || action == "restartManager") require(b.value("epoch").toInt(-1) >= 0);
    if (action == "notification") require(b.value("notice").toInteger() > 0);
    if (present(b.value("page"))) {
        static const QSet<QString> pages = {"sessions", "permissions", "runtime", "settings"};
        require(pages.contains(b.value("page").toString()));
    }
    if (action == "applySettings" || action == "saveSettings") {
        const auto edits = b.value("changes").toArray();
        require(b.value("version").toInt() > 0 && !edits.isEmpty() && edits.size() <= 128);
        QSet<QString> keys;
        for (const QJsonValue edit : edits) {
            const auto key = edit["key"].toString();
            require(!key.isEmpty() && key.size() <= 90 && !keys.contains(key) && edit["value"].toString().size() <= 1024);
            keys.insert(key);
        }
    } else require(!present(b.value("changes")));
}

} // namespace CuaMux::Panel::Detail
