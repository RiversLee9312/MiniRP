export const calendarDatePatterns = Object.fromEntries(Object.entries({
    month: { month: "long" },
    caption: { month: "long", year: "numeric" },
    day: { day: "numeric" },
    weekday: { weekday: "narrow" },
    weekdayLabel: { weekday: "long" },
    year: { year: "numeric" },
    date: { dateStyle: "medium" },
    dateLabel: { dateStyle: "full" },
}).map(([key, options]) => [key, { calendar: "gregory", ...options }]));
