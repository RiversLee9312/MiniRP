import Markdown, { defaultUrlTransform } from "react-markdown";
import remarkGfm from "remark-gfm";
import remarkMath from "remark-math-extended";
import rehypeKatex from "rehype-katex";
import "katex/dist/katex.min.css";
import { refineReplyMath } from "./reply-math.js";

const markdownPlugins = [remarkGfm, [remarkMath, { backslashDelimiters: true }], refineReplyMath];
const mathRenderer = [[rehypeKatex, { trust: false, strict: "ignore", maxExpand: 200, maxSize: 25 }]];
const isAsset = (url) => typeof url === "string" && url.startsWith("minirp://assets/");
const external = (url) => /^https?:\/\//i.test(url || "");

export default function ReplyMarkdown({ block, openAction, display }) {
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
            table: ({ children }) => <div className="table-scroll"><table>{children}</table></div>,
          }}>
          {block.content}
        </Markdown>;
}
