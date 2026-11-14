-- migrate:up
-- Branch nehad (2026-11-14): the office books an appointment from the panel («حجز جديد»), for a client who called or came
-- in. The same rules as Hazem's bookings, inside the same lock (hazem.book_appointment): one open booking per service for a
-- client (B-08), never over another booking or hold (with the buffer).
-- B-05 / S-04 (DECISIONS v1.4: «الدفع مقدمًا بـ InstaPay أو محفظة كاش بس، مفيش كاش»): the client has paid in advance by
-- InstaPay or the wallet, and the person who books has seen the transfer, the way a person reviews a receipt (the system never
-- says it was paid on its own). The payment is verified by that person, and its time is the payment's time (proof_at): the
-- cancellation, the refund within 24 hours and the credit for another time (B-22) treat it like any paid booking.
-- The client is told with the approved confirmation text when the person asks for it (payment_verified). The lawyer's
-- calendar and the reminders take it like any confirmed appointment.

ALTER TABLE hazem.appointments ADD COLUMN booked_by uuid REFERENCES hazem.panel_users (id);
COMMENT ON COLUMN hazem.appointments.booked_by IS 'The panel account that booked it from the panel; NULL: booked by Hazem on WhatsApp.';

ALTER TABLE hazem.payments ADD COLUMN paid_via text CHECK (paid_via IN ('instapay', 'wallet'));
COMMENT ON COLUMN hazem.payments.paid_via IS 'How the transfer of a booking made from the panel came (InstaPay or the wallet); NULL for a receipt sent on WhatsApp.';

CREATE FUNCTION hazem.book_by_office(
  p_id uuid, p_person uuid, p_service text, p_start timestamptz, p_end timestamptz, p_amount int, p_buffer_minutes int,
  p_matter text, p_call_app text, p_by uuid, p_paid_via text, p_tell boolean)
RETURNS jsonb LANGUAGE plpgsql SET search_path = hazem, pg_temp AS $$
DECLARE
  v_id uuid;
  v_buffer interval := make_interval(mins => GREATEST(p_buffer_minutes, 0));
BEGIN
  IF p_service NOT IN ('consultation_phone_video', 'consultation_office')
     OR p_paid_via IS NULL OR p_paid_via NOT IN ('instapay', 'wallet')
     OR p_end <= p_start OR p_start <= now() THEN
    RETURN jsonb_build_object('status', 'invalid');
  END IF;

  PERFORM pg_advisory_xact_lock(hashtext('hazem.appointments'));

  SELECT id INTO v_id FROM hazem.appointments
   WHERE person_id = p_person AND service = p_service AND state IN ('confirmed', 'pending_payment') AND ends_at > now()
   LIMIT 1;
  IF FOUND THEN
    RETURN jsonb_build_object('status', 'already_booked', 'id', v_id); -- B-08: one open booking per service
  END IF;

  IF EXISTS (SELECT 1 FROM hazem.appointments
              WHERE state IN ('confirmed', 'pending_payment')
                AND tstzrange(starts_at - v_buffer, ends_at + v_buffer) && tstzrange(p_start, p_end)) THEN
    RETURN jsonb_build_object('status', 'taken');
  END IF;

  INSERT INTO hazem.appointments (id, person_id, service, starts_at, ends_at, amount, matter_type, booked_turn_id, state,
                                  calendar_state, call_app, booked_by)
  VALUES (p_id, p_person, p_service, p_start, p_end, p_amount, p_matter, 'panel:' || p_id::text, 'confirmed', 'create',
          CASE WHEN p_service = 'consultation_phone_video' THEN p_call_app END, p_by);
  INSERT INTO hazem.payments (appointment_id, amount_due, state, amount_received, proof_at, paid_via, reviewed_by, reviewed_at,
                              client_notice, notice_kind)
  VALUES (p_id, p_amount, 'verified', p_amount, now(), p_paid_via, p_by, now(),
          CASE WHEN p_tell THEN 'pending' END, CASE WHEN p_tell THEN 'payment_verified' END);
  RETURN jsonb_build_object('status', 'booked', 'id', p_id);
END $$;

GRANT EXECUTE ON FUNCTION hazem.book_by_office(uuid, uuid, text, timestamptz, timestamptz, int, int, text, text, uuid, text, boolean) TO office_api;
REVOKE ALL ON FUNCTION hazem.book_by_office(uuid, uuid, text, timestamptz, timestamptz, int, int, text, text, uuid, text, boolean) FROM PUBLIC;

-- migrate:down
DROP FUNCTION hazem.book_by_office(uuid, uuid, text, timestamptz, timestamptz, int, int, text, text, uuid, text, boolean);
ALTER TABLE hazem.payments DROP COLUMN paid_via;
ALTER TABLE hazem.appointments DROP COLUMN booked_by;
