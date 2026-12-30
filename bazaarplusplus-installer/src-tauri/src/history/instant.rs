//! The mod stores Unix milliseconds. History DTOs and stream records use RFC 3339.

use rusqlite::types::Type;
use time::{format_description::well_known::Rfc3339, Date, Duration, OffsetDateTime, UtcOffset};

pub(crate) fn local_now() -> OffsetDateTime {
    OffsetDateTime::now_local().unwrap_or_else(|_| OffsetDateTime::now_utc())
}

pub(crate) fn millis(value: OffsetDateTime) -> i64 {
    value.unix_timestamp() * 1000 + i64::from(value.millisecond())
}

pub(crate) fn now_millis() -> i64 {
    millis(OffsetDateTime::now_utc())
}

pub(crate) fn parse_millis(value: &str) -> Option<i64> {
    OffsetDateTime::parse(value.trim(), &Rfc3339)
        .ok()
        .map(millis)
}

// AutoSi uses whole groups of three fractional digits, including trailing zeroes.
pub(crate) fn timestamp(value: OffsetDateTime, use_z: bool) -> String {
    let mut text = value
        .replace_nanosecond(0)
        .expect("zero nanoseconds")
        .format(&Rfc3339)
        .expect("RFC 3339 timestamp");
    if !use_z && text.ends_with('Z') {
        text.pop();
        text.push_str("+00:00");
    }
    let nanos = value.nanosecond();
    if nanos != 0 {
        let mut fraction = format!(".{nanos:09}");
        while fraction.ends_with("000") {
            fraction.truncate(fraction.len() - 3);
        }
        text.insert_str(19, &fraction);
    }
    text
}

pub(crate) fn utc_text(millis: i64) -> Option<String> {
    let value = OffsetDateTime::from_unix_timestamp_nanos(i128::from(millis) * 1_000_000).ok()?;
    (value.year() >= 0).then(|| timestamp(value, true))
}

pub(crate) fn local_text(millis: i64, utc_offset_minutes: i64) -> Option<String> {
    if !(-1439..=1439).contains(&utc_offset_minutes) {
        return None;
    }
    let offset = UtcOffset::from_whole_seconds(utc_offset_minutes as i32 * 60).ok()?;
    let value = OffsetDateTime::from_unix_timestamp_nanos(i128::from(millis) * 1_000_000)
        .ok()?
        .checked_to_offset(offset)?;
    (value.year() >= 0).then(|| timestamp(value, false))
}

pub(crate) fn utc_column(row: &rusqlite::Row<'_>, index: usize) -> rusqlite::Result<String> {
    let millis: i64 = row.get(index)?;
    utc_text(millis).ok_or_else(|| out_of_range(index, millis))
}

pub(crate) fn optional_utc_column(
    row: &rusqlite::Row<'_>,
    index: usize,
) -> rusqlite::Result<Option<String>> {
    row.get::<_, Option<i64>>(index)?
        .map(|millis| utc_text(millis).ok_or_else(|| out_of_range(index, millis)))
        .transpose()
}

// Fixed-offset fixtures can use a clock independent of the system zone.
fn offset_at(now: OffsetDateTime) -> impl Fn(OffsetDateTime) -> UtcOffset {
    let local = UtcOffset::local_offset_at(now) == Ok(now.offset());
    move |instant| {
        if local {
            UtcOffset::local_offset_at(instant).unwrap_or(now.offset())
        } else {
            now.offset()
        }
    }
}

pub(crate) fn local_days_ago(now: OffsetDateTime, days: i64) -> OffsetDateTime {
    // Elapsed days can cross a DST change. Folder cleanup needs the date at
    // the cutoff's offset, even when the current offset differs by an hour.
    let cutoff = now - Duration::days(days);
    cutoff.to_offset(offset_at(now)(cutoff))
}

pub(crate) fn local_day_start(now: OffsetDateTime, date: Date) -> Option<OffsetDateTime> {
    day_start(date, offset_at(now))
}

// Probe both sides of midnight, then round-trip each candidate through the
// zone. A gap has no valid candidate and a fold has two. Take the earlier one.
fn day_start(
    date: Date,
    offset_at: impl Fn(OffsetDateTime) -> UtcOffset,
) -> Option<OffsetDateTime> {
    let midnight = date.midnight().assume_utc();
    let offsets = [
        offset_at(midnight - Duration::DAY),
        offset_at(midnight + Duration::DAY),
    ];
    [0, 1, 12].into_iter().find_map(|hour| {
        let wall = date.with_hms(hour, 0, 0).ok()?;
        offsets
            .into_iter()
            .map(|offset| wall.assume_offset(offset))
            .filter(|&instant| offset_at(instant) == instant.offset())
            .min()
    })
}

fn out_of_range(index: usize, millis: i64) -> rusqlite::Error {
    rusqlite::Error::FromSqlConversionFailure(
        index,
        Type::Integer,
        format!("{millis} is not a representable Unix-millisecond instant").into(),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn midnight_gap_and_fold() {
        let midnight = OffsetDateTime::UNIX_EPOCH;
        let east = UtcOffset::from_hms(1, 0, 0).unwrap();
        let gap = day_start(midnight.date(), |t| {
            if t < midnight {
                UtcOffset::UTC
            } else {
                east
            }
        });
        assert_eq!(gap.unwrap().hour(), 1);
        let fold = day_start(midnight.date(), |t| {
            if t < midnight {
                east
            } else {
                UtcOffset::UTC
            }
        });
        assert_eq!(fold.unwrap(), midnight - Duration::HOUR);
    }

    #[test]
    fn fraction_precision_and_negative_millis() {
        for (nanos, digits) in [
            (120_000_000, "120"),
            (10_200, "000010200"),
            (120_000, "000120"),
        ] {
            let value = OffsetDateTime::from_unix_timestamp_nanos(nanos).unwrap();
            assert_eq!(
                timestamp(value, false),
                format!("1970-01-01T00:00:00.{digits}+00:00")
            );
        }
        assert_eq!(parse_millis("1969-12-31T23:59:59.999999Z"), Some(-1));
    }

    #[test]
    fn instants_format_as_rfc3339_text() {
        assert_eq!(
            utc_text(1_767_258_600_000).as_deref(),
            Some("2026-01-01T09:10:00Z")
        );
        assert_eq!(
            utc_text(1_767_258_600_123).as_deref(),
            Some("2026-01-01T09:10:00.123Z")
        );
        assert_eq!(
            local_text(1_767_258_600_000, 480).as_deref(),
            Some("2026-01-01T17:10:00+08:00")
        );
        assert_eq!(utc_text(i64::MAX), None);
    }
}
