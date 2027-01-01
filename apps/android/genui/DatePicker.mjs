import { Calendar } from "@openuidev/react-components";
import { parseStructuredRules, useFormValidation, useStateField } from "@openuidev/react-lang";
import { createContext, createElement as h, useContext, useEffect, useId, useMemo, useRef, useState } from "react";
import { defineI18n } from "../../../sdk/javascript/index.js";
import { calendarDatePatterns } from "./calendar-date-patterns.mjs";
import messages from "./date-picker-messages.json" with { type: "json" };
import { localizedDateFormatter } from "./locale-date-formats.mjs";

export const SurfaceLocale = createContext({ locale: "en", rtl: false });
const translate = defineI18n({ defaultLocale: "en", locales: messages });

function readDate(text) {
    if (typeof text !== "string" || !/^\d{4}-\d{2}-\d{2}$/.test(text)) return undefined;
    const [year, month, day] = text.split("-").map(Number);
    const date = new Date(2000, 0, 1);
    date.setFullYear(year, month - 1, day);
    return date.getFullYear() === year && date.getMonth() === month - 1 && date.getDate() === day ? date : undefined;
}

function writeDate(date) {
    const year = date.getFullYear();
    const month = date.getMonth() + 1;
    const day = date.getDate();
    return `${String(year).padStart(4, "0")}-${String(month).padStart(2, "0")}-${String(day).padStart(2, "0")}`;
}

function firstWeekday(locale) {
    const tag = new Intl.Locale(locale);
    const preferred = tag.getWeekInfo?.() ?? tag.weekInfo;
    if (preferred) return preferred.firstDay % 7;
    // Older WebViews implement Intl.Locale without week information.
    const region = tag.maximize().region;
    if (["AF", "BH", "DJ", "DZ", "EG", "IQ", "IR", "JO", "KW", "LY", "OM", "QA", "SD", "SY"].includes(region)) return 6;
    if (["BD", "BR", "CA", "CO", "DO", "ET", "GT", "HK", "ID", "IL", "IN", "JP", "KE", "KH", "KR", "LA", "MM", "MX", "NP", "PA",
        "PE", "PH", "PK", "PR", "SA", "TH", "TW", "US", "VE", "ZA"].includes(region)) return 0;
    return 1;
}

function calendarLanguage(language) {
    let locale = "en-US";
    try { locale = Intl.getCanonicalLocales(language)[0] ?? locale; }
    catch (error) { if (!(error instanceof RangeError)) throw error; }
    const t = (key) => translate(locale, key);
    const tag = new Intl.Locale(locale);
    const data = MINIRP_CALENDAR_FORMATS[tag.baseName] ?? MINIRP_CALENDAR_FORMATS[tag.language];
    // Chromium can report Punjabi as supported while displaying numeric month codes.
    const format = (key) => localizedDateFormatter(locale, calendarDatePatterns, data, key, tag.language === "pa").format;
    const list = new Intl.ListFormat([locale, "en-US"], { type: "unit" });
    const month = format("month");
    const caption = format("caption");
    const day = format("dateLabel");
    return {
        t,
        locale,
        date: format("date"),
        weekStartsOn: firstWeekday(locale),
        formatters: {
            formatCaption: caption,
            formatDay: format("day"),
            formatMonthDropdown: month,
            formatWeekdayName: format("weekday"),
            formatYearDropdown: format("year"),
        },
        labels: {
            labelNav: () => t("choose"),
            labelGrid: caption,
            labelMonthDropdown: () => t("month"),
            labelYearDropdown: () => t("year"),
            labelNext: () => t("next"),
            labelPrevious: () => t("previous"),
            labelWeekday: format("weekdayLabel"),
            labelDayButton: (date, modifiers) => list.format([day(date), modifiers.today && t("today"),
                modifiers.selected && t("selected")].filter(Boolean)),
        },
    };
}

function CalendarSelect({ options = [], className, value, onChange, disabled, style, "aria-label": label }) {
    return h("select", { className, value, onChange, disabled, style, "aria-label": label },
        options.map((option) => h("option", { key: option.value, value: option.value, disabled: option.disabled }, option.label)));
}

const dropdowns = { MonthsDropdown: CalendarSelect, YearsDropdown: CalendarSelect };

export function LocalizedDatePicker({ props, statementId }) {
    const id = useId();
    const name = statementId || props.label || id;
    const field = useStateField(name, props.value);
    const form = useFormValidation();
    const { locale, rtl } = useContext(SurfaceLocale);
    const language = useMemo(() => calendarLanguage(locale), [locale]);
    const ruleDefinition = JSON.stringify(props.rules ?? null);
    const rules = useMemo(() => parseStructuredRules(JSON.parse(ruleDefinition)), [ruleDefinition]);
    const required = rules.some((rule) => rule.type === "required");
    const value = useRef(field.value);
    value.current = field.value;
    const register = form?.registerField;
    const unregister = form?.unregisterField;
    useEffect(() => {
        if (!register || !unregister || rules.length === 0) return;
        register(name, rules, () => value.current);
        return () => unregister(name);
    }, [name, rules, register, unregister]);

    const [open, setOpen] = useState(false);
    const trigger = useRef(null);
    const selected = readDate(field.value);
    const min = readDate(props.min);
    const max = readDate(props.max);
    const validRange = !min || !max || min <= max;
    const today = new Date();
    const start = min ?? new Date(Math.min(1900, (max ?? selected ?? today).getFullYear()), 0);
    const end = max ?? new Date(Math.max(2100, (min ?? selected ?? today).getFullYear()), 11);
    const error = form?.errors[name];
    const caption = selected ? language.date(selected) : language.t("choose");
    const close = () => {
        setOpen(false);
        trigger.current?.focus();
    };

    return h("div", { className: "card-date-field", onBlur: (event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
    }, onKeyDown: (event) => {
        if (open && event.key === "Escape") { event.stopPropagation(); close(); }
    } },
        props.label && h("label", { htmlFor: id }, props.label, required && h("span", { "aria-hidden": true }, " *")),
        h("button", { id, ref: trigger, type: "button", "aria-expanded": open,
            "aria-controls": open ? id + "-calendar" : undefined,
            "aria-invalid": error ? true : undefined, "aria-describedby": error ? id + "-error" : undefined,
            onClick: () => setOpen(!open) }, caption, h("span", { "aria-hidden": true }, "▾")),
        error && h("span", { id: id + "-error", role: "alert" }, required && !field.value ? language.t("required") : error),
        open && h("div", { className: "card-date-calendar" }, h(Calendar, {
            id: id + "-calendar", lang: language.locale, dir: rtl ? "rtl" : "ltr", mode: "single", components: dropdowns, selected,
            defaultMonth: selected ?? (min && min > today ? min : max && max < today ? max : undefined),
            startMonth: validRange ? start : undefined, endMonth: validRange ? end : undefined,
            disabled: validRange ? [min && { before: min }, max && { after: max }].filter(Boolean) : true,
            weekStartsOn: language.weekStartsOn, formatters: language.formatters, labels: language.labels,
            onSelect: (date) => {
                field.setValue(date ? writeDate(date) : "");
                form?.clearFieldError(name);
                close();
            },
        })),
    );
}
