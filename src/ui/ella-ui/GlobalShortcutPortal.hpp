#pragma once

#include <QObject>

#ifdef ELLA_HAVE_LIBPORTAL
typedef struct _GCancellable GCancellable;
typedef struct _GPtrArray GPtrArray;
typedef struct _XdpGlobalShortcutsSession XdpGlobalShortcutsSession;
typedef struct _XdpPortal XdpPortal;
#endif

class GlobalShortcutPortal final : public QObject
{
    Q_OBJECT

  public:
    explicit GlobalShortcutPortal(QObject* parent = nullptr);
    ~GlobalShortcutPortal() override;

    void requestActivationShortcut();
    void disable();
    [[nodiscard]] bool supported() const;

  signals:
    void activated();
    void statusChanged(const QString& status);

  private:
#ifdef ELLA_HAVE_LIBPORTAL
    static void sessionCreated(void* source, void* result, void* userData);
    static void shortcutsBound(void* source, void* result, void* userData);
    static void shortcutActivated(XdpGlobalShortcutsSession* session, const char* shortcutId,
                                  unsigned long long timestamp, void* options, void* userData);

    XdpPortal* m_portal{};
    XdpGlobalShortcutsSession* m_session{};
    GCancellable* m_cancellable{};
    GPtrArray* m_shortcuts{};
#endif
};
