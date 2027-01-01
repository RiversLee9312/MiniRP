/// <reference lib="esnext.disposable" />
export type Json = null | boolean | number | string | Json[] | { [name: string]: Json };
export type JsonObject = { [name: string]: Json };
export type URLType = "asset" | "container" | "path" | "skill" | "hook" | "web";
export type TypedURL<T extends URLType> = Readonly<{ type: T; href: string }>;
export type WebURL = TypedURL<"web">;

export function parseURL<T extends URLType, H extends string>(text: H, expectedType: T):
    T extends "web" ? TypedURL<T> : TypedURL<T> & { readonly href: H };
export type PluginUrlScheme = "minirp" | "minichat";

export type HookURL = TypedURL<"hook">;
export type HookUrl = HookURL;

export type EventUrl = HookUrl;
export type AssetURL = TypedURL<"asset">;

export type UUID = `${string}-${string}-${string}-${string}-${string}`;

export type ConversationAgent = "chat" | "env" | "preset";
export type SessionAgent = ConversationAgent | "search" | "fetch" | "temporary";
