#pragma once

#include <QString>

enum class PresentationState
{
    Idle,
    Listening,
    Transcribing,
    Routing,
    Thinking,
    Acting,
    Speaking,
    WaitingForPermission,
    Error,
    Offline
};

inline QString presentationStateName(PresentationState state)
{
    switch (state)
    {
    case PresentationState::Idle:
        return QStringLiteral("Ready");
    case PresentationState::Listening:
        return QStringLiteral("Listening");
    case PresentationState::Transcribing:
        return QStringLiteral("Transcribing");
    case PresentationState::Routing:
        return QStringLiteral("Choosing the best route");
    case PresentationState::Thinking:
        return QStringLiteral("Thinking");
    case PresentationState::Acting:
        return QStringLiteral("Working");
    case PresentationState::Speaking:
        return QStringLiteral("Speaking");
    case PresentationState::WaitingForPermission:
        return QStringLiteral("Waiting for permission");
    case PresentationState::Error:
        return QStringLiteral("Needs attention");
    case PresentationState::Offline:
        return QStringLiteral("Offline");
    }
    return QStringLiteral("Ready");
}
