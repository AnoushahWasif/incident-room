-- Tasks, and what's needed to notice that two people changed the same thing.
--
-- changed_at is the number of the event that last changed the row. Someone changing it says which number they were
-- looking at. If it has moved on since, their change is refused instead of silently undoing someone else's.

CREATE TABLE tasks (
    id          uuid    PRIMARY KEY,
    incident_id uuid    NOT NULL REFERENCES incidents (id),
    title       text    NOT NULL CHECK (char_length(title) BETWEEN 1 AND 200),
    assignee_id uuid    REFERENCES users (id),
    done        boolean NOT NULL DEFAULT false,
    changed_at  integer NOT NULL CHECK (changed_at > 0)
);
CREATE INDEX tasks_incident ON tasks (incident_id);

-- Every incident's first event sets its severity.
ALTER TABLE incidents ADD COLUMN severity_changed_at integer NOT NULL DEFAULT 1;

GRANT SELECT ON tasks TO incident_room_app;
GRANT INSERT (id, incident_id, title, assignee_id, changed_at) ON tasks TO incident_room_app;
GRANT UPDATE (title, assignee_id, done, changed_at) ON tasks TO incident_room_app;
GRANT UPDATE (severity_changed_at) ON incidents TO incident_room_app;
