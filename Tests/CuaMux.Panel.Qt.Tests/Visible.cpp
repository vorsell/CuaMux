// Interactive, synthetic Qt checks. Opt in explicitly with --visible and a Matrix.json fixture.
// The mock transport never starts. No global key, mouse, or real authority is used.
#include "App/PanelWindow.h"
#include <QApplication>
#include <QElapsedTimer>
#include <QEventLoop>
#include <QFile>
#include <QJsonDocument>
#include <QPointer>
#include <QPaintEvent>
#include <QScrollBar>
#include <QTabBar>
#include <QWindow>
#include <algorithm>
#include <array>
#include <iostream>
#include <stdexcept>
#ifdef Q_OS_WIN
#include "Platforms/Windows/VisibleSample.h"
#endif

using namespace CuaMux::Panel;

namespace {
void check(bool ok,const char* why)
{
    if (!ok) throw std::runtime_error(why);
}

template<class T=QPushButton> T* control(QWidget& parent,const QString& name)
{
    auto w = parent.findChild<T*>(name);
    if (!w) throw std::runtime_error(("missing " + name).toStdString());
    return w;
}

void settle(int ms)
{
    QEventLoop events;
    QTimer::singleShot(ms, &events, &QEventLoop::quit);
    events.exec();
}

struct PaintCount final : QObject {
    int count = 0;
    int complete = 0;
    bool eventFilter(QObject* target,QEvent* event) override
    {
        if (event->type()==QEvent::Paint) {
            ++count;
            auto area=static_cast<QPaintEvent*>(event)->region();
            if(QRegion(static_cast<QWidget*>(target)->rect()).subtracted(area).isEmpty()) ++complete;
        }
        return false;
    }
};

// Time to complete both widget paints, not monitor FPS. Wait for natural updates,
// never call repaint/render/grab to force a successful sample.
double painted(PaintCount& body, PaintCount& head, const std::function<void()>& change)
{
    const int b=body.count, h=head.count;
    QElapsedTimer elapsed;
    elapsed.start();
    change();
    do {
        QApplication::processEvents();
        if (body.count>b && head.count>h) return elapsed.nsecsElapsed()/1e6;
        settle(1);
    } while (elapsed.elapsed()<1500);
    throw std::runtime_error("no fresh table and header paint");
}

void matrix(PanelWindow& window, const QJsonObject& state)
{
    auto tabs=control<QTabBar>(window,"SettingTabs");
    tabs->setCurrentIndex(tabs->count()-1);
    control(window,"GroupsTab")->click();
    auto table=control<QTableWidget>(window,"GroupTable");
    settle(180);
    auto header=table->horizontalHeader();
    auto bar=table->horizontalScrollBar();
    check(window.windowHandle()->isExposed() && table->isVisible() && table->columnCount()==26,"matrix not exposed");
    PaintCount body,head;
    table->viewport()->installEventFilter(&body);
    header->viewport()->installEventFilter(&head);
    // A long merged label is pinned to the viewport, not to the scrolled pixels.
    // A strip paint can pass the index checks below while leaving old text visible.
    const int origin=bar->maximum()/2;
    check(origin>100,"missing horizontal scroll range");
    bar->setValue(origin);
    settle(80);
    bar->setSliderDown(true);
    int refreshed=0;
    for (int step=1;step<=40;++step) {
        const int x=origin+(step<=20?step:40-step)*3;
        const auto before=head.complete;
        painted(body,head,[&]{bar->setSliderPosition(x);});
        check(bar->value()==x && header->offset()==x,"slider and header offsets differ");
        if(head.complete>before) ++refreshed;
    }
    bar->setSliderDown(false);
    std::cout<<"HEADER complete="<<refreshed<<"/40 dpr="<<window.devicePixelRatioF()<<std::endl;
    check(refreshed==40,"partial redraw of pinned header after a small drag");
    bar->setValue(0);
    settle(80);
    const auto rebuild=painted(body,head,[&]{control(window,"expandSettings")->click();});
    check(table->columnCount()==256 && table->rowCount()==12 && bar->maximum()>120,"wrong permission fixture");
    table->setCurrentCell(0,0);
    bar->setValue(0);
    settle(100);
    const QPersistentModelIndex selected(table->currentIndex());
    const int frozen=table->verticalHeader()->geometry().left();
    const auto max=bar->maximum();
    std::cout<<"MATRIX dpr="<<window.devicePixelRatioF()<<" rebuildMs="<<rebuild
             <<" columns="<<table->columnCount()<<" scrollPx="<<max<<"\n";
    for (int pass=0;pass<2;++pass) {
        constexpr int steps=120;
        std::array<double,steps> times{};
        for(int i=1;i<=steps;++i) {
            const int x=max*(pass ? steps-i : i)/steps;
            times[i-1]=painted(body,head,[&]{
                if (pass) window.apply(state);
                bar->setValue(x);
            });
            check(selected.isValid() && table->currentIndex()==selected && bar->value()==x &&
                  table->verticalHeader()->isVisible() && table->verticalHeader()->geometry().left()==frozen &&
                  table->columnAt(0)==header->logicalIndexAt(0) && table->columnAt(0)>=0 &&
                  window.windowHandle()->isExposed(),"selection, frozen label, header or exposure changed");
#ifdef Q_OS_WIN
            if (i==1 || i==60 || i==steps)
                check(sampleOwned(*window.windowHandle(),table->viewport()),"matrix covered");
#endif
            // Allow the compositor to present between independent measurements.
            settle(16);
        }
        std::sort(times.begin(),times.end());
        std::cout<<"SCROLL steps="<<steps<<" pushed="<<pass<<" p50ms="<<times[59]
                 <<" p95ms="<<times[113]<<" maxMs="<<times.back()
                 <<" above33ms="<<std::count_if(times.begin(),times.end(),[](double ms){return ms>33.34;})<<std::endl;
    }
    check(bar->value()==0,"matrix did not return");
    std::cout<<"PASS visible 256-column matrix, stable index and fixed header throughout both passes\n";
}

// A queued observation follows the initial paint batch. A second observation checks
// the settled image. Hide or cover the window and the observation does not pass.
struct DialogWatch final : QObject {
    QElapsedTimer clock;
    QPointer<QDialog> dialog;
    PaintCount body,cancel,confirm;
    qint64 firstMs=-1;
    bool firstPaint=false,finished=false,defaultCancel=false;
#ifdef Q_OS_WIN
    Ink first, mid, last;
    qint64 midMs=-1;
    bool noTransition=false, requested=false;
#endif
    bool eventFilter(QObject* obj,QEvent* e) override
    {
        if (e->type()!=QEvent::Show || obj->objectName()!="ReviewDialog" || dialog) return false;
        dialog=qobject_cast<QDialog*>(obj);
        if (!dialog) return false;
        clock.start();
#ifdef Q_OS_WIN
        if (noTransition) requested=disableTransition(dialog);
#endif
        auto label=dialog->findChild<QLabel*>("ReviewExplanation");
        auto no=dialog->findChild<QPushButton*>("CancelAction");
        auto yes=dialog->findChild<QPushButton*>("ConfirmAction");
        if (!label || !no || !yes) return false;
        label->installEventFilter(&body);
        no->installEventFilter(&cancel);
        yes->installEventFilter(&confirm);
        dialog->installEventFilter(&parent);
        parent.onPaint=[this,label,no,yes]{
            QTimer::singleShot(0,dialog,[this,label,no,yes]{
                firstPaint=body.count && cancel.count && confirm.count && !label->text().isEmpty();
#ifdef Q_OS_WIN
                first=readInk(dialog,label,no,yes);
#endif
                firstMs=clock.elapsed();
            });
        };
#ifdef Q_OS_WIN
        QTimer::singleShot(130,dialog,[this,label,no,yes]{
            mid=readInk(dialog,label,no,yes);
            midMs=clock.elapsed();
        });
#endif
        QTimer::singleShot(350,dialog,[this,label,no,yes]{
#ifdef Q_OS_WIN
            last=readInk(dialog,label,no,yes);
#endif
            defaultCancel=no->isDefault() && !yes->isDefault();
            finished=true;
            no->click();
        });
        return false;
    }
private:
    struct FirstPaint final : QObject {
        std::function<void()> onPaint;
        bool eventFilter(QObject*,QEvent* e) override
        {
            if (e->type()==QEvent::Paint && onPaint) {
                auto fn=std::move(onPaint);
                onPaint={};
                fn();
            }
            return false;
        }
    } parent;
};

void dialogs(PanelWindow& window)
{
    auto actors=control<QTableWidget>(window,"ActorList");
    actors->selectRow(0);
    auto button=control(window,"unassign");
    check(button->isEnabled(),"missing synthetic grant");
    settle(150);
    for (int i=0;i<8;++i) {
        DialogWatch watch;
#ifdef Q_OS_WIN
        watch.noTransition=(i%2)==1;
#endif
        qApp->installEventFilter(&watch);
        QTimer::singleShot(2500,&watch,[&]{
            for (auto popup:window.findChildren<QDialog*>())
                if (popup->isVisible() && popup->objectName()=="ReviewDialog") popup->reject();
        });
        button->click();
        qApp->removeEventFilter(&watch);
        std::cout<<"DIALOG open="<<i+1<<" firstMs="<<watch.firstMs<<" batch="<<watch.firstPaint;
#ifdef Q_OS_WIN
        std::cout<<" disableTransition="<<watch.requested<<" early="<<watch.first
                 <<" midMs="<<watch.midMs<<" mid="<<watch.mid<<" settled="<<watch.last;
#endif
        std::cout<<std::endl;
        check(watch.finished && watch.defaultCancel && watch.firstPaint && watch.firstMs>=0 &&
              button->isEnabled() && actors->currentRow()==0,"incomplete confirmation paint, focus or cancellation");
#ifdef Q_OS_WIN
        if (!watch.first.hasText()) std::cout<<"OBS incomplete first desktop sample\n";
        check(watch.noTransition==watch.requested,"per-dialog transition request failed");
        check(watch.first.owned && watch.mid.owned && watch.last.owned,"confirmation covered or sampling failed");
        check(watch.last.hasText(),"blank confirmation at 350 ms");
#endif
        settle(90);
    }
    std::cout<<"PASS eight populated first Qt paint batches and cancellations\n";
}
} // namespace

void measureVisible(PanelWindow& window,const QString& file)
{
    QFile f(file);
    check(f.open(QFile::ReadOnly),"cannot open visible fixture");
    const auto sample=QJsonDocument::fromJson(f.readAll()).object();
    check(sample["settings"].isObject() && sample["groups"].isObject(),"invalid fixture");
    check(qApp->platformName()!="offscreen" && qApp->platformName()!="minimal","real desktop required");
    const QJsonObject actor{{"name","Qt sample"},{"id","demo-client-01"},{"version",1},{"rights",QJsonArray{"Read"}}};
    const QJsonObject runtime{{"epoch",1},{"audit",true},{"simulated",true}};
    const QJsonObject view{{"actors",QJsonArray{actor}},{"runtime",runtime}};
    QJsonObject state{{"settings",sample["settings"]},{"groups",sample["groups"]},{"view",view},
                      {"mode","window"},{"focus",false}};
    window.setWindowTitle("CuaMux Qt - 3E display check");
    window.setWindowFlag(Qt::WindowStaysOnTopHint);
    int revision=0;
    for (bool dark:{false,true}) {
        state["revision"]=++revision;
        state["theme"]=dark?"dark":"light";
        state["language"]=dark?"en":"zh";
        state["page"]="settings";
        window.apply(state);
        std::cout<<"THEME "<<(dark?"dark/en":"light/zh")<<std::endl;
        matrix(window,state);
        state["revision"]=++revision;
        state["page"]="permissions";
        window.apply(state);
        dialogs(window);
        // Always return to the collapsed model before changing languages.
        state["revision"]=++revision;
        state["page"]="settings";
        window.apply(state);
        control(window,"expandSettings")->click();
    }
    window.hide();
}
