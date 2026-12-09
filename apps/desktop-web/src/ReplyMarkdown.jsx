import { isValidElement, useState } from "react";
import Prism from "prismjs";
import "prismjs/components/prism-bash";
import "prismjs/components/prism-csharp";
import "prismjs/components/prism-json";
import "prismjs/components/prism-python";
import "prismjs/components/prism-sql";
import "prismjs/components/prism-typescript";
import { IconButton } from "./ui.jsx";
import Markdown, { defaultUrlTransform } from "react-markdown";
import remarkGfm from "remark-gfm";
import remarkMath from "remark-math-extended";
import rehypeKatex from "rehype-katex";
import "katex/dist/katex.min.css";
import { refineReplyMath } from "./reply-math.js";

Prism.manual = true;

const markdownPlugins = [remarkGfm, [remarkMath, { backslashDelimiters: true }], refineReplyMath];
const mathRenderer = [[rehypeKatex, { trust: false, strict: "ignore", maxExpand: 200, maxSize: 25 }]];
const isAsset = (url) => typeof url === "string" && url.startsWith("minirp://assets/");
const external = (url) => /^https?:\/\//i.test(url || "");

function codeTokens(tokens) {
  return tokens.map((token, index) => typeof token === "string" ? token :
    <span key={index} className={"token " + token.type}>
      {Array.isArray(token.content) ? codeTokens(token.content) : token.content}
    </span>);
}

function CodeBlock({ children, t }) {
  const [copied, setCopied] = useState(false);
  const code = isValidElement(children) ? children.props : null;
  const source = typeof code?.children === "string" ? code.children : "";
  const language = code?.className?.match(/\blanguage-([\w-]+)/)?.[1]?.toLowerCase();
  const grammar = language && Object.hasOwn(Prism.languages, language) && Prism.languages[language];
  return <div className="reply-code" dir="ltr">
    {t && source && <IconButton icon={copied ? "check" : "content_copy"} label={t(copied ? "copied" : "copy")}
      onClick={async () => {
        try { await navigator.clipboard.writeText(source.replace(/\n$/, "")); setCopied(true); }
        catch { setCopied(false); }
      }} />}
    <pre>{grammar && source.length < 50000 ? <code className={code.className}>{codeTokens(Prism.tokenize(source, grammar))}</code> : children}</pre>
  </div>;
}

export default function ReplyMarkdown({ block, openAction, display, t }) {
  return <Markdown remarkPlugins={markdownPlugins} rehypePlugins={mathRenderer} skipHtml
          urlTransform={(url) => isAsset(url) ? url : defaultUrlTransform(url)}
          components={{
            a: ({ href, children }) => isAsset(href)
              ? block.asset_links?.[href] ? <a href={display(href)} download>{children}</a>
                : openAction ? <button className="inline-link" type="button" onClick={() => openAction(block, { type: "link", url: href })}>{children}</button> : <span>{children}</span>
              : external(href) ? <a href={href} target="_blank" rel="noreferrer">{children}</a> : <span>{children}</span>,
            img: ({ src, alt }) => isAsset(src) && block.asset_links?.[src]
              ? <img loading="lazy" src={display(src, true)} alt={alt || ""} />
              : external(src) ? <img loading="lazy" src={src} alt={alt || ""} referrerPolicy="no-referrer" /> : null,
            p: ({ children }) => <p dir="auto">{children}</p>,
            li: ({ children }) => <li dir="auto">{children}</li>,
            table: ({ children }) => <div className="table-scroll" dir="auto"><table>{children}</table></div>,
            pre: ({ children }) => <CodeBlock {...{ children, t }} />,
          }}>
          {block.content}
        </Markdown>;
}
