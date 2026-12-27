#include "Indicators.h"
#include <QDateTime>

namespace CuaMux::Panel {
QString runState(const QJsonObject& r)
{
    return r["stopped"].toBool()?"stopped":r["locked"].toBool()?"locked":r["paused"].toBool()?"paused":"running";
}

QString remaining(qint64 until)
{
    if (!until) return "—";
    const auto seconds=qMax<qint64>(0,until-QDateTime::currentMSecsSinceEpoch())/1000;
    return QString("%1:%2:%3").arg(seconds/3600,2,10,QChar('0')).arg(seconds/60%60,2,10,QChar('0'))
                              .arg(seconds%60,2,10,QChar('0'));
}

QString planText(const QJsonObject& r, const Text& t)
{
    if (r["shutdownAt"].isDouble()) return t("afterState").replace("{0}",remaining(r["shutdownAt"].toInteger()));
    if (r["idleDeadline"].isDouble()) return t("idleRemaining").replace("{0}",remaining(r["idleDeadline"].toInteger()));
    if (r["idlePlan"].isDouble()) return t("idleState").replace("{0}",QString::number(r["idlePlan"].toInt()));
    if (r["preparing"].toBool()) return t("preparing");
    return {};
}

QString hotkeyText(const QJsonObject& r, const Text& t)
{
    const auto key=r["hotkeySwitching"].toBool()?"keySwitching":r["simulated"].toBool()?"keySimulated":
        !r["hotkeyEnabled"].toBool()?"keyOff":r["hook"].toBool()?"keyOn":"keyUnavailable";
    auto parts = r["stopHotkey"].toString().split('+');
    for (auto& p : parts) p=p.trimmed();
    return t(key)+"\n"+parts.join(" + ");
}

TrayVisual trayVisual(const QJsonObject& view, const Text& t)
{
    const auto r=view["runtime"].toObject();
    const bool active=!view["sessions"].toArray().isEmpty() || r["active"].toInt()>0;
    const bool ready=r["executor"].toBool() || r["elevatedExecutor"].toBool();
    const QString status=r["stopped"].toBool()?"Stopped":r["paused"].toBool()?"Paused":
        active?"Active":ready?"Idle":"Standby";
    int pending=0;
    for (const QJsonValue item:view["tickets"].toArray())
        if (item["state"]=="Pending" && item["mode"]!="TwoStep") ++pending;
    const bool warning=!r["audit"].toBool() || r["stopFault"].toBool() || r["checkTarget"].toBool();
    const bool broker=r["broker"].toBool();
    const auto badge=warning?"Warning":pending?"Pending":broker?"Broker":"";
    QStringList lines{"CuaMux",t(status=="Idle"?"trayIdle":status=="Active"?"trayActive":status.toLower())};
    if (warning) lines<<t("trayWarning");
    if (pending) lines<<t("pendingTip").replace("{0}",QString::number(pending));
    if (broker) lines<<t("broker");
    if (r["locked"].toBool()) lines<<t("locked");
    return {status+badge,lines.join(" · "),pending};
}
} // namespace CuaMux::Panel
