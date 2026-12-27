#pragma once
#include <QIcon>
#include <QTableView>
#include <QVBoxLayout>

namespace CuaMux::Panel::Design {
inline constexpr int gutter=14;
inline constexpr int inset=16;
inline constexpr int radius=13;

enum class Status { Active, Waiting, Stopped };
inline constexpr int statusRole=Qt::UserRole+2;
void statusColumn(QTableView* table, int column);
QVBoxLayout* sheet(QBoxLayout* parent, int stretch=0);
void theme(QWidget& host, bool dark, bool contrast);
void role(QWidget* widget, const QString& value);
QColor ink(const QWidget& widget,bool accent=false);
QIcon glyph(const QString& name, const QColor& ink);
} // namespace CuaMux::Panel::Design
