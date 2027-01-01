// Compile the Gregorian local-date patterns used by the UI with Node's full ICU data.
export function buildDateFormats(locale, patterns) {
    if (!Intl.DateTimeFormat.supportedLocalesOf(locale).length) {
        throw new Error(`Node has no date format data for ${locale}.`);
    }
    const number = new Intl.NumberFormat(locale, { useGrouping: false });
    const digits = Array.from({ length: 10 }, (_, digit) => number.format(digit));
    return {
        digits,
        formats: Object.fromEntries(Object.entries(patterns).map(([key, options]) => {
            const date = new Intl.DateTimeFormat(locale, { ...options, timeZone: "UTC" });
            if (date.resolvedOptions().calendar !== "gregory") return [key, null];
            const sample = (month, day, hour) => date.formatToParts(new Date(Date.UTC(2028, month, day, hour, 5)));
            // Keep the contextual month spelling and punctuation as returned by ICU.
            const months = Array.from({ length: 12 }, (_, month) => sample(month, 2, 1).map(({ type, value }) => {
                if (type === "year" || type === "day" || type === "hour" || type === "minute") {
                    return [type, Array.from(value).length];
                }
                if (type === "weekday" || type === "dayPeriod") return [type];
                return value;
            }));
            const parts = months[0].filter(Array.isArray).map(([type]) => type);
            const firstMonth = JSON.stringify(months[0]);
            return [key, {
                months: months.every(month => JSON.stringify(month) === firstMonth) ? [months[0]] : months,
                // January 2, 2028 is Sunday, matching Date#getDay().
                weekday: parts.includes("weekday") ? Array.from({ length: 7 }, (_, day) =>
                    sample(0, 2 + day, 1).find(part => part.type === "weekday").value) : undefined,
                dayPeriod: parts.includes("dayPeriod") ? [1, 13].map(hour =>
                    sample(0, 2, hour).find(part => part.type === "dayPeriod").value) : undefined,
                hourCycle: date.resolvedOptions().hourCycle,
            }];
        })),
    };
}

// Keep using the native formatter where the browser ships data for this locale.
// On browsers with a reduced ICU build, use the same app locale's build-time data.
export function localizedDateFormatter(locale, patterns, data, key, forceFallback = false) {
    const options = patterns[key];
    const format = data?.formats[key];
    if (!format || (!forceFallback && Intl.DateTimeFormat.supportedLocalesOf(locale).length)) {
        return new Intl.DateTimeFormat([locale, "en-US"], options);
    }
    return {
        format(date) {
            const hours = date.getHours();
            const hour = {
                h11: hours % 12, h12: hours % 12 || 12, h23: hours, h24: hours || 24,
            }[format.hourCycle];
            const values = {
                year: date.getFullYear(), day: date.getDate(), hour, minute: date.getMinutes(),
                weekday: format.weekday?.[date.getDay()], dayPeriod: format.dayPeriod?.[Math.floor(hours / 12)],
            };
            return (format.months[date.getMonth()] ?? format.months[0]).map(part => {
                if (typeof part === "string") return part;
                const [type, width] = part;
                if (!width) return values[type];
                const value = type === "year" && width === 2 ? values.year % 100 : values[type];
                return String(value).padStart(type === "year" && width !== 2 ? 1 : width, "0")
                    .replace(/[0-9]/g, digit => data.digits[digit]);
            }).join("");
        },
    };
}
