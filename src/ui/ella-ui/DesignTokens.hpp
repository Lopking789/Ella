#pragma once

#include <QColor>
#include <QString>

namespace EllaDesign
{
namespace Color
{
inline const QColor Background{QStringLiteral("#07070B")};
inline const QColor Elevated{QStringLiteral("#0C0B12")};
inline const QColor Lavender{QStringLiteral("#D2C3F6")};
inline const QColor DeepViolet{QStringLiteral("#36255C")};
inline const QColor Accent{QStringLiteral("#9F70FF")};
inline const QColor Text{QStringLiteral("#F7F3FF")};
inline const QColor TextSecondary{QStringLiteral("#BDB4CC")};
inline const QColor TextMuted{QStringLiteral("#81798D")};
inline const QColor Success{QStringLiteral("#9BE4CE")};
inline const QColor Warning{QStringLiteral("#D9B978")};
inline const QColor Error{QStringLiteral("#D47B91")};
inline const QColor Rosy{QStringLiteral("#E59AB9")};
} // namespace Color

namespace Glass
{
inline constexpr int SubtleAlpha = 13;
inline constexpr int StandardAlpha = 25;
inline constexpr int HoverAlpha = 38;
inline constexpr int ActiveAlpha = 46;
inline constexpr int StrongVioletAlpha = 64;
inline constexpr int BorderAlpha = 51;
inline constexpr int BorderHoverAlpha = 89;
inline constexpr int GlowAlpha = 71;
} // namespace Glass

namespace Spacing
{
inline constexpr int Xs = 4;
inline constexpr int Sm = 8;
inline constexpr int Md = 12;
inline constexpr int Lg = 18;
inline constexpr int Xl = 26;
inline constexpr int Xxl = 34;
} // namespace Spacing

namespace Radius
{
inline constexpr int Control = 9;
inline constexpr int Button = 11;
inline constexpr int Card = 16;
inline constexpr int Surface = 20;
} // namespace Radius

namespace Motion
{
inline constexpr int FastMs = 170;
inline constexpr int NormalMs = 250;
inline constexpr int AmbientMs = 850;
} // namespace Motion

namespace Typography
{
inline constexpr int BodyPx = 13;
inline constexpr int SmallPx = 11;
inline constexpr int HeroPx = 27;
} // namespace Typography

namespace Layout
{
inline constexpr int DrawerWidth = 304;
inline constexpr int TopBarHeight = 58;
} // namespace Layout

inline const QColor Text = Color::Text;
inline const QColor Lavender = Color::Lavender;
inline const QColor Violet = Color::Accent;
inline const QColor DeepViolet = Color::DeepViolet;
inline const QColor Mint = Color::Success;
inline const QColor Cyan = Color::Lavender;
inline const QColor Amber = Color::Warning;
inline const QColor Red = Color::Error;
inline constexpr int MotionFastMs = Motion::FastMs;
inline constexpr int MotionNormalMs = Motion::NormalMs;
inline constexpr int DrawerWidth = Layout::DrawerWidth;
} // namespace EllaDesign
