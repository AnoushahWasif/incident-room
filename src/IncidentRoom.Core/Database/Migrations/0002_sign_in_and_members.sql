-- Signing in, changing who is on an incident, and the keys that protect the session cookie.

ALTER TABLE users
    -- NULL: this person can't sign in.
    ADD COLUMN password_hash   text,
    ADD COLUMN disabled_at     timestamptz,
    -- Part of every session. Raising it ends all of someone's sessions.
    ADD COLUMN session_version integer NOT NULL DEFAULT 1,
    ADD COLUMN sign_in_tries   integer NOT NULL DEFAULT 0,
    ADD COLUMN locked_until    timestamptz;

-- Shared by every copy of the server, so that each can read a cookie another one made.
CREATE TABLE data_protection_keys (
    id            uuid        PRIMARY KEY DEFAULT gen_random_uuid(),
    friendly_name text        NOT NULL,
    xml           text        NOT NULL,
    created_at    timestamptz NOT NULL DEFAULT now()
);

GRANT UPDATE (password_hash, disabled_at, session_version, sign_in_tries, locked_until) ON users TO incident_room_app;
GRANT UPDATE (role) ON incident_members TO incident_room_app;
GRANT DELETE ON incident_members TO incident_room_app;
GRANT SELECT, INSERT ON data_protection_keys TO incident_room_app;
