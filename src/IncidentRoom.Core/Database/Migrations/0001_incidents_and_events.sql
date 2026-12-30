-- Incidents, who is on them, and everything that happened, in order.
--
-- The role incident_room_app must already exist: creating roles needs more rights than the migrator should have.
-- The app only gets what is granted at the bottom.

CREATE TABLE users (
    id           uuid        PRIMARY KEY,
    email        text        NOT NULL CHECK (char_length(email) BETWEEN 3 AND 320),
    display_name text        NOT NULL CHECK (char_length(display_name) BETWEEN 1 AND 100),
    created_at   timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX users_email ON users (lower(email));

CREATE TABLE incidents (
    id         uuid        PRIMARY KEY,
    title      text        NOT NULL CHECK (char_length(title) BETWEEN 1 AND 200),
    -- 1 is the worst.
    severity   smallint    NOT NULL CHECK (severity BETWEEN 1 AND 4),
    status     text        NOT NULL DEFAULT 'open' CHECK (status IN ('open', 'closed')),
    -- The number of the newest event. Only the trigger below changes it.
    last_event integer     NOT NULL DEFAULT 0 CHECK (last_event >= 0),
    opened_at  timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE incident_members (
    incident_id uuid NOT NULL REFERENCES incidents (id),
    user_id     uuid NOT NULL REFERENCES users (id),
    role        text NOT NULL CHECK (role IN ('lead', 'responder', 'viewer')),
    PRIMARY KEY (incident_id, user_id)
);
CREATE INDEX incident_members_user ON incident_members (user_id);

CREATE TABLE incident_events (
    incident_id uuid        NOT NULL REFERENCES incidents (id),
    number      integer     NOT NULL,
    -- Made up by whoever sends the change, so that sending it again can be recognised.
    request_id  uuid        NOT NULL,
    author_id   uuid        NOT NULL REFERENCES users (id),
    kind        text        NOT NULL CHECK (kind ~ '^[a-z]+\.[a-z_]+$'),
    data        jsonb       NOT NULL CHECK (jsonb_typeof(data) = 'object' AND octet_length(data::text) <= 20000),
    at          timestamptz NOT NULL,
    PRIMARY KEY (incident_id, number),
    UNIQUE (incident_id, request_id)
);

-- Gives each event the next number. The update locks the incident's row until the transaction ends, so numbers are
-- handed out in the order the events are saved, and a rollback gives its number back. A sequence would do neither.
-- It runs with the owner's rights, because the app itself can't touch last_event.
CREATE FUNCTION number_incident_event() RETURNS trigger
    LANGUAGE plpgsql SECURITY DEFINER SET search_path = public, pg_temp AS $$
BEGIN
    UPDATE incidents SET last_event = last_event + 1 WHERE id = NEW.incident_id
        RETURNING last_event INTO NEW.number;
    IF NOT FOUND THEN
        RAISE foreign_key_violation USING MESSAGE = 'There is no such incident.';
    END IF;
    -- After the lock, so the times run in the same order as the numbers.
    NEW.at := clock_timestamp();
    RETURN NEW;
END
$$;

CREATE TRIGGER incident_events_number BEFORE INSERT ON incident_events
    FOR EACH ROW EXECUTE FUNCTION number_incident_event();

GRANT SELECT ON schema_migrations, users, incidents, incident_members, incident_events TO incident_room_app;
GRANT INSERT ON users, incident_members TO incident_room_app;
GRANT INSERT (id, title, severity) ON incidents TO incident_room_app;
GRANT UPDATE (title, severity, status) ON incidents TO incident_room_app;
-- No UPDATE or DELETE: a mistake is put right with another event. No say over the number or the time either.
GRANT INSERT (incident_id, request_id, author_id, kind, data) ON incident_events TO incident_room_app;
