#include "GlobalShortcutPortal.hpp"

#include <QMetaObject>
#include <QString>

#ifdef ELLA_HAVE_LIBPORTAL
#ifdef signals
#undef signals
#endif
#include <gio/gio.h>
#include <libportal/portal.h>
#endif

GlobalShortcutPortal::GlobalShortcutPortal(QObject* parent) : QObject(parent)
{
#ifdef ELLA_HAVE_LIBPORTAL
    m_portal = xdp_portal_new();
    m_cancellable = g_cancellable_new();
#endif
}

GlobalShortcutPortal::~GlobalShortcutPortal()
{
    disable();
#ifdef ELLA_HAVE_LIBPORTAL
    if (m_cancellable != nullptr)
    {
        g_object_unref(m_cancellable);
    }
    if (m_portal != nullptr)
    {
        g_object_unref(m_portal);
    }
#endif
}

bool GlobalShortcutPortal::supported() const
{
#ifdef ELLA_HAVE_LIBPORTAL
    return m_portal != nullptr;
#else
    return false;
#endif
}

void GlobalShortcutPortal::requestActivationShortcut()
{
#ifdef ELLA_HAVE_LIBPORTAL
    if (m_portal == nullptr)
    {
        emit statusChanged(QStringLiteral("Global shortcuts portal is unavailable."));
        return;
    }
    if (m_session != nullptr)
    {
        emit statusChanged(QStringLiteral("Wayland activation shortcut is ready."));
        return;
    }
    if (g_cancellable_is_cancelled(m_cancellable))
    {
        g_object_unref(m_cancellable);
        m_cancellable = g_cancellable_new();
    }
    emit statusChanged(QStringLiteral("Requesting a Wayland activation shortcut…"));
    xdp_portal_create_global_shortcuts_session(
        m_portal, m_cancellable, reinterpret_cast<GAsyncReadyCallback>(sessionCreated), this);
#else
    emit statusChanged(QStringLiteral("Ella was built without libportal global shortcuts."));
#endif
}

void GlobalShortcutPortal::disable()
{
#ifdef ELLA_HAVE_LIBPORTAL
    if (m_cancellable != nullptr)
    {
        g_cancellable_cancel(m_cancellable);
    }
    if (m_shortcuts != nullptr)
    {
        g_ptr_array_unref(m_shortcuts);
        m_shortcuts = nullptr;
    }
    if (m_session != nullptr)
    {
        xdp_global_shortcuts_session_close(m_session);
        g_object_unref(m_session);
        m_session = nullptr;
    }
#endif
}

#ifdef ELLA_HAVE_LIBPORTAL
void GlobalShortcutPortal::sessionCreated(void* source, void* result, void* userData)
{
    auto* self = static_cast<GlobalShortcutPortal*>(userData);
    GError* error = nullptr;
    self->m_session = xdp_portal_create_global_shortcuts_session_finish(
        static_cast<XdpPortal*>(source), static_cast<GAsyncResult*>(result), &error);
    if (self->m_session == nullptr)
    {
        const auto message = error == nullptr ? QStringLiteral("unknown portal error")
                                              : QString::fromUtf8(error->message);
        if (error != nullptr)
        {
            g_error_free(error);
        }
        emit self->statusChanged(QStringLiteral("Global shortcut request failed: %1").arg(message));
        return;
    }

    g_signal_connect(self->m_session, "activated", G_CALLBACK(shortcutActivated), self);
    self->m_shortcuts =
        g_ptr_array_new_with_free_func(reinterpret_cast<GDestroyNotify>(xdp_global_shortcut_free));
    g_ptr_array_add(self->m_shortcuts,
                    xdp_global_shortcut_new("activate-ella", "Show or hide Ella", "<Super>space"));
    xdp_global_shortcuts_session_bind_shortcuts(
        self->m_session, self->m_shortcuts, nullptr, self->m_cancellable,
        reinterpret_cast<GAsyncReadyCallback>(shortcutsBound), self);
}

void GlobalShortcutPortal::shortcutsBound(void* source, void* result, void* userData)
{
    auto* self = static_cast<GlobalShortcutPortal*>(userData);
    GError* error = nullptr;
    auto* assigned = xdp_global_shortcuts_session_bind_shortcuts_finish(
        static_cast<XdpGlobalShortcutsSession*>(source), static_cast<GAsyncResult*>(result),
        &error);
    if (self->m_shortcuts != nullptr)
    {
        g_ptr_array_unref(self->m_shortcuts);
        self->m_shortcuts = nullptr;
    }
    if (assigned == nullptr)
    {
        const auto message = error == nullptr ? QStringLiteral("permission was not granted")
                                              : QString::fromUtf8(error->message);
        if (error != nullptr)
        {
            g_error_free(error);
        }
        emit self->statusChanged(QStringLiteral("Global shortcut unavailable: %1").arg(message));
        return;
    }
    const auto assignedCount = assigned->len;
    g_ptr_array_unref(assigned);
    emit self->statusChanged(assignedCount > 0
                                 ? QStringLiteral("Wayland activation shortcut is ready.")
                                 : QStringLiteral("No Wayland activation shortcut was assigned."));
}

void GlobalShortcutPortal::shortcutActivated(XdpGlobalShortcutsSession*, const char* shortcutId,
                                             unsigned long long, void*, void* userData)
{
    if (g_strcmp0(shortcutId, "activate-ella") != 0)
    {
        return;
    }
    auto* self = static_cast<GlobalShortcutPortal*>(userData);
    QMetaObject::invokeMethod(self, [self] { emit self->activated(); }, Qt::QueuedConnection);
}
#endif
