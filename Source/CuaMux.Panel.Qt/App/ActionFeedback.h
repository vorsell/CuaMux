#pragma once
#include <QString>

namespace CuaMux::Panel {

// A late success for another request cannot resolve a write with an unknown outcome.
// Clear it only on a new user action after the entire previous group has settled.
class ActionFeedback {
public:
    void begin()
    {
        if (!pending) unknown = false;
        ++pending;
    }

    void finish(const QString& code)
    {
        --pending;
        unknown |= code == "RESULT_UNKNOWN" || code == "DISCONNECTED";
    }

    bool uncertain() const { return unknown; }
    bool uncertainOnDisconnect() const { return unknown || pending > 0; }

private:
    int pending = 0;
    bool unknown = false;
};

} // namespace CuaMux::Panel
