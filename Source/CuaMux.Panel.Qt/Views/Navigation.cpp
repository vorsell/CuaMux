#include "Navigation.h"
#include "Design.h"
#include "Models/Indicators.h"
#include "Models/Languages.h"
#include <QStyle>
#include <QCoreApplication>

namespace CuaMux::Panel {
Navigation::Navigation(Text translate) : t(std::move(translate))
{
    auto box=new QVBoxLayout(this);
    box->setContentsMargins(0,2,0,4);
    box->setSpacing(6);
    auto wordmark=new QHBoxLayout;
    logo=new QLabel;
    logo->setAlignment(Qt::AlignCenter);
    logo->setFixedSize(38,40);
    wordmark->addWidget(logo);
    wordmark->addWidget(brand=named(new QLabel("CuaMux"),"Brand"),1);
    box->addLayout(wordmark);
    box->addSpacing(6);
    collapse=addButton(box,"ToggleRail",{},this,[this]{layoutRail();});
    collapse->setCheckable(true);
    for (const QString& key:QStringList{"sessions","permissions","runtime","settings"}) {
        auto b=addButton(box,"Nav."+key,{},this,[this,key]{if(navigate) navigate(key);});
        b->setCheckable(true);
        b->setIconSize({19,19});
        pages.insert(key,b);
        if (key=="sessions" || key=="permissions") {
            auto count=named(new QLabel(b),"NavCount");
            count->setAttribute(Qt::WA_TransparentForMouseEvents);
            auto inside=new QHBoxLayout(b);
            inside->setContentsMargins(0,0,8,0);
            inside->addWidget(count,0,Qt::AlignRight|Qt::AlignVCenter);
            counts.insert(key,count);
        }
    }
    box->addStretch();
    appearance=addButton(box,"ToggleAppearance",{},this,[this]{
        if (collapse->isChecked()) { collapse->setChecked(false); appearance->setChecked(true); }
        layoutRail();
    });
    appearance->setCheckable(true);
    appearance->setChecked(true);
    fields=new QWidget;
    auto controls=new QVBoxLayout(fields);
    controls->setContentsMargins(5,0,5,4);
    controls->setSpacing(5);
    for (const auto& id:QStringList{"Language","Theme"}) {
        auto title=named(plain({}),id+"Title");
        Design::role(title,"muted");
        controls->addWidget(title);
        auto combo=named(new QComboBox,id);
        title->setBuddy(combo);
        combo->setSizeAdjustPolicy(QComboBox::AdjustToMinimumContentsLengthWithIcon);
        combo->setMinimumContentsLength(5);
        controls->addWidget(combo);
        if (id=="Language") languages=combo; else themes=combo;
    }
    const auto& packs=Languages::installed();
    for (const auto& code:packs.codes()) languages->addItem(packs.name(code),code);
    for (const auto& id:QStringList{"system","light","dark"}) themes->addItem(id,id);
    box->addWidget(fields);
    auto separator=named(new QFrame,"Separator");
    separator->setFixedHeight(1);
    box->addWidget(separator);
    box->addWidget(status=named(plain({}),"Status"));
    box->addWidget(environment=named(plain({}),"Environment"));
    box->addWidget(plan=named(plain({}),"PlanStatus"));
    for (auto label:{status,environment,plan}) label->setIndent(7);
    setFixedWidth(158);
}

void Navigation::layoutRail()
{
    const bool slim=collapse->isChecked();
    setUpdatesEnabled(false);
    setFixedWidth(slim?50:158);
    brand->setVisible(!slim);
    logo->setPixmap(QIcon(QCoreApplication::applicationDirPath()+"/Assets/Icons/Idle.ico").pixmap(28,28));
    logo->setToolTip("CuaMux");
    const auto ink=Design::ink(*this);
    const auto toggle=t(slim?"expandRail":"foldRail");
    collapse->setIcon(Design::glyph(slim?"expand":"fold",ink));
    collapse->setAccessibleName(toggle);
    collapse->setToolTip(toggle);
    collapse->setText(slim?QString():toggle);
    appearance->setText(slim?QString():t("appearance"));
    appearance->setAccessibleName(t("appearance"));
    appearance->setToolTip(t("appearance"));
    appearance->setIcon(Design::glyph("appearance",ink));
    // A label disappearing must not change the hit target or move the following pages.
    const int rowHeight=qMax(40,fontMetrics().height()+18);
    for(auto b:{appearance,collapse}) {
        Design::role(b,slim?"slim":"rail");
        b->setIconSize({19,19});
        b->setFixedHeight(rowHeight);
    }
    fields->setVisible(!slim && appearance->isChecked());
    for(auto combo:{languages,themes}) {
        auto title=fields->findChild<QLabel*>(combo->objectName()+"Title");
        title->setText(t(combo->objectName().toLower()));
        combo->setAccessibleName(title->text());
    }
    for(auto it=pages.begin();it!=pages.end();++it) {
        auto b=it.value();
        const auto caption=t(it.key());
        Design::role(b,slim?"slim":"rail");
        b->setFixedHeight(rowHeight);
        b->setText(slim?QString():caption);
        b->setIcon(Design::glyph(it.key(),Design::ink(*this,it.key()==selected)));
        if (counts.contains(it.key())) {
            auto count=counts[it.key()];
            count->setVisible(!count->text().isEmpty());
            b->layout()->setContentsMargins(0,0,slim?0:8,0);
            b->layout()->setAlignment(count,Qt::AlignRight|(slim?Qt::AlignTop:Qt::AlignVCenter));
        }
        const auto tail=counts.contains(it.key())&&!counts[it.key()]->text().isEmpty()?"  ("+counts[it.key()]->text()+")":QString();
        b->setAccessibleName(caption+tail);
        b->setToolTip(caption+tail);
    }
    updateStatus(latest);
    setUpdatesEnabled(true);
}

void Navigation::refresh(const QString& page,int sessions,int pending)
{
    selected=page;
    for(auto it=pages.begin();it!=pages.end();++it) it.value()->setChecked(it.key()==page);
    counts["sessions"]->setText(sessions?QString::number(sessions):QString());
    counts["permissions"]->setText(pending?QString::number(pending):QString());
    layoutRail();
}

void Navigation::updateStatus(const QJsonObject& runtime)
{
    latest=runtime;
    const bool slim=collapse->isChecked();
    const auto state=runState(runtime);
    const auto current=t(state);
    const auto source=t(runtime["simulated"].toBool()?"mock":"live");
    const auto schedule=planText(runtime,t);
    const bool alert=state=="stopped" || state=="locked";
    if(status->property("alert").toBool()!=alert) {
        status->setProperty("alert",alert);
        status->style()->unpolish(status);
        status->style()->polish(status);
    }
    status->setText(slim?QString("●"):"●  "+current);
    status->setAlignment(slim?Qt::AlignCenter:Qt::AlignLeft|Qt::AlignVCenter);
    status->setAccessibleName(current+" · "+source+" "+schedule);
    status->setToolTip(status->accessibleName());
    environment->setText(source);
    environment->setVisible(!slim);
    plan->setText(schedule);
    plan->setVisible(!slim && !schedule.isEmpty());
}
} // namespace CuaMux::Panel
