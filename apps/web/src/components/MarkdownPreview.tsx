import { useEffect, useState } from 'react';
import ReactMarkdown from 'react-markdown';
import remarkGfm from 'remark-gfm';
import styles from './MarkdownPreview.module.css';
function Highlight({ code, language }: { code: string; language: string }) {
  const [tokens, setTokens] = useState<Array<Array<{ content: string; color?: string }>> | null>(
    null,
  );
  useEffect(() => {
    let active = true;
    void import('shiki').then(async ({ codeToTokens }) => {
      try {
        const result = await codeToTokens(code, {
          lang: language as Parameters<typeof codeToTokens>[1]['lang'],
          theme: 'github-dark',
        });
        if (active) setTokens(result.tokens);
      } catch {
        /* Unknown languages use readable plain text. */
      }
    });
    return () => {
      active = false;
    };
  }, [code, language]);
  return (
    <code>
      {tokens
        ? tokens.map((line, index) => (
            <span key={index}>
              {line.map((token, tokenIndex) => (
                <span key={tokenIndex} style={{ color: token.color }}>
                  {token.content}
                </span>
              ))}
              {'\n'}
            </span>
          ))
        : code}
    </code>
  );
}
export default function MarkdownPreview({ text }: { text: string }) {
  return (
    <article aria-label="Markdown preview" className={styles.prose}>
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
        skipHtml
        components={{
          code({ children, className }) {
            const language = /language-(\S+)/.exec(className ?? '')?.[1];
            return language ? (
              <Highlight code={String(children).replace(/\n$/, '')} language={language} />
            ) : (
              <code className={className}>{children}</code>
            );
          },
        }}
      >
        {text}
      </ReactMarkdown>
    </article>
  );
}
