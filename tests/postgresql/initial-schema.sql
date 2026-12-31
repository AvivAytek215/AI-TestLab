-- Run with psql against the isolated Compose database. All fixtures are rolled back.
\set ON_ERROR_STOP on
BEGIN;

DO $$
BEGIN
    IF current_database() <> 'aitestlab_dev' OR current_user <> 'aitestlab_local' THEN
        RAISE EXCEPTION 'Expected the local AI-TestLab development database';
    END IF;
    IF NOT EXISTS (SELECT FROM "__EFMigrationsHistory"
                   WHERE "MigrationId" = '20261231140754_InitialCreate' AND "ProductVersion" = '10.0.16') THEN
        RAISE EXCEPTION 'Missing initial migration';
    END IF;
END $$;

INSERT INTO test_runs (id, device_id, started_at_utc_ticks, started_at_offset_minutes)
VALUES (gen_random_uuid(), 'probe', 0, 840) RETURNING id AS run_id \gset
INSERT INTO test_runs (id, device_id, started_at_utc_ticks, started_at_offset_minutes)
VALUES (gen_random_uuid(), 'upper boundary', 3155378975999999999, -840);
INSERT INTO measurements (test_run_id, id, position, type, unit, value, allowed_min, allowed_max)
VALUES (:'run_id', gen_random_uuid(), 0, 'Voltage', 'V', 7, 5, 5);

-- A different constraint or an unexpected SQL error must fail the check.
CREATE FUNCTION pg_temp.expect_rejection(statement text, expected text) RETURNS void
LANGUAGE plpgsql AS $$
DECLARE
    actual text;
BEGIN
    EXECUTE statement;
    RAISE EXCEPTION 'Expected rejection by %', expected;
EXCEPTION WHEN check_violation OR unique_violation OR foreign_key_violation THEN
    GET STACKED DIAGNOSTICS actual = CONSTRAINT_NAME;
    IF actual IS DISTINCT FROM expected THEN
        RAISE;
    END IF;
END $$;

SELECT pg_temp.expect_rejection(
    format('UPDATE measurements SET %I = %L WHERE test_run_id = %L', col, special, :'run_id'),
    'ck_measurements_' || col || '_finite')
FROM unnest(ARRAY['value', 'allowed_min', 'allowed_max']) AS cols(col)
CROSS JOIN unnest(ARRAY['NaN', 'Infinity', '-Infinity']) AS vals(special);

SELECT pg_temp.expect_rejection(
    format('UPDATE test_runs SET %s WHERE id = %L', assignment, :'run_id'), constraint_name)
FROM (VALUES
    ('started_at_offset_minutes = 841', 'ck_test_runs_offset'),
    ('started_at_offset_minutes = -841, started_at_utc_ticks = 600000000000', 'ck_test_runs_offset'),
    ('started_at_utc_ticks = -1', 'ck_test_runs_utc_ticks'),
    ('started_at_utc_ticks = 3155378976000000000, started_at_offset_minutes = -1', 'ck_test_runs_utc_ticks'),
    ('started_at_offset_minutes = -1', 'ck_test_runs_local_ticks'),
    ('started_at_utc_ticks = 3155378975999999999', 'ck_test_runs_local_ticks'),
    ('started_at_utc_ticks = 9223372036854775807', 'ck_test_runs_local_ticks')
) AS cases(assignment, constraint_name);

SELECT pg_temp.expect_rejection(
    format('UPDATE measurements SET %s WHERE test_run_id = %L', assignment, :'run_id'), constraint_name)
FROM (VALUES
    ('position = -1', 'ck_measurements_position'),
    ('allowed_min = 6', 'ck_measurements_range'),
    ('type = '' ''', 'ck_measurements_type'),
    ('unit = ''''', 'ck_measurements_unit')
) AS cases(assignment, constraint_name);

SELECT pg_temp.expect_rejection(
    format('UPDATE test_runs SET device_id = %L WHERE id = %L', E'\t', :'run_id'), 'ck_test_runs_device_id');
SELECT pg_temp.expect_rejection(
    format('INSERT INTO measurements (test_run_id, id, position, type, unit, value, allowed_min, allowed_max)
            VALUES (%L, gen_random_uuid(), 0, ''Current'', ''A'', 1, 0, 2)', :'run_id'),
    'IX_measurements_test_run_id_position');
SELECT pg_temp.expect_rejection(
    format('DELETE FROM test_runs WHERE id = %L', :'run_id'), 'FK_measurements_test_runs_test_run_id');

ROLLBACK;
\echo Initial PostgreSQL schema checks passed.
