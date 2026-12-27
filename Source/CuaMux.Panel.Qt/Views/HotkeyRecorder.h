#pragma once
#include "Ui.h"
#include <QKeyEvent>
#include <QLineEdit>

namespace CuaMux::Panel {
// One focused keystroke only. Never install a hook or disarm the real stop key.
class HotkeyRecorder final : public QPushButton {
    QLineEdit* field;
    const QString label, help;
    bool sampling=false;
    void finish() { sampling=false; setText(label); }
public:
    HotkeyRecorder(const Text& t, QLineEdit* editor)
        : field(editor),label(t("recordHotkey")),help(t("recordHelp"))
    {
        setText(label);
        setToolTip(help);
        setAccessibleDescription(help);
        connect(this,&QPushButton::clicked,this,[this] {
            if (sampling) { finish(); return; }
            setFocus();
            sampling=true;
            setText("…");
        });
    }
protected:
    bool event(QEvent* e) override
    {
        if (sampling && e->type()==QEvent::ShortcutOverride) {
            e->accept();
            return true;
        }
        if (sampling && (e->type()==QEvent::FocusOut || e->type()==QEvent::Hide ||
            (e->type()==QEvent::EnabledChange && !isEnabled()))) finish();
        return QPushButton::event(e);
    }
    void keyPressEvent(QKeyEvent* e) override
    {
        if (!sampling) return QPushButton::keyPressEvent(e);
        e->accept();
        if (e->isAutoRepeat()) return;
        const auto key=e->key();
        const auto mods=e->modifiers();
        if (key==Qt::Key_Escape && !mods) { finish(); return; }
        if (key==Qt::Key_Control || key==Qt::Key_Shift || key==Qt::Key_Alt || key==Qt::Key_Meta) return;
        QStringList parts;
        if (mods & Qt::ControlModifier) parts<<"Ctrl";
        if (mods & Qt::AltModifier) parts<<"Alt";
        if (mods & Qt::ShiftModifier) parts<<"Shift";
        if (mods & Qt::MetaModifier) parts<<"Win";
        if (key>=Qt::Key_F1 && key<=Qt::Key_F24 && key!=Qt::Key_F12) parts<<QString("F%1").arg(key-Qt::Key_F1+1);
        else if (parts.isEmpty()) return;
        else if (key==Qt::Key_Escape) parts<<"Esc";
        else if (key==Qt::Key_Pause) parts<<"Pause";
        else if ((key>='0' && key<='9') || (key>='A' && key<='Z')) parts<<QString(QChar(key));
        else return;
        finish();
        field->setText(parts.join('+'));
    }
};
} // namespace CuaMux::Panel
