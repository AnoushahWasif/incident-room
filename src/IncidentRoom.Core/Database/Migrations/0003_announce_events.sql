-- Tells every copy of the server that an incident has something new. PostgreSQL sends it when the transaction commits,
-- and not at all if it rolls back. It carries only the incident's id: who may see the event is checked when it's read.
CREATE OR REPLACE FUNCTION number_incident_event() RETURNS trigger
    LANGUAGE plpgsql SECURITY DEFINER SET search_path = public, pg_temp AS $$
BEGIN
    UPDATE incidents SET last_event = last_event + 1 WHERE id = NEW.incident_id
        RETURNING last_event INTO NEW.number;
    IF NOT FOUND THEN
        RAISE foreign_key_violation USING MESSAGE = 'There is no such incident.';
    END IF;
    -- After the lock, so the times run in the same order as the numbers.
    NEW.at := clock_timestamp();
    PERFORM pg_notify('incident_events', NEW.incident_id::text);
    RETURN NEW;
END
$$;
