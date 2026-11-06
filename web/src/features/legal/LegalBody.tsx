import { useMemo } from 'react';

type Block = { id: string; kind: 'p'; text: string } | { id: string; kind: 'ul'; items: { id: string; text: string }[] };

/**
 * Turns the plain-text body of a legal section into paragraphs and bullet lists:
 * a blank line starts a new paragraph, and consecutive lines that start with "- " form a list.
 * Everything is rendered as text, never as HTML.
 */
function parseBody(body: string): Block[] {
  const blocks: Block[] = [];
  let counter = 0;
  for (const chunk of body.split('\n\n')) {
    let list: Extract<Block, { kind: 'ul' }> | null = null;
    for (const line of chunk.split('\n')) {
      counter += 1;
      if (line.startsWith('- ')) {
        if (!list) {
          list = { id: `b${counter}`, kind: 'ul', items: [] };
          blocks.push(list);
        }
        list.items.push({ id: `i${counter}`, text: line.slice(2) });
      } else {
        list = null;
        blocks.push({ id: `b${counter}`, kind: 'p', text: line });
      }
    }
  }
  return blocks;
}

export interface LegalBodyProps {
  body: string;
  className?: string;
  listClassName?: string;
}

/** The text of one legal section. */
export function LegalBody({ body, className, listClassName }: LegalBodyProps) {
  const blocks = useMemo(() => parseBody(body), [body]);
  return (
    <>
      {blocks.map((block) =>
        block.kind === 'p' ? (
          <p key={block.id} className={className}>
            {block.text}
          </p>
        ) : (
          <ul key={block.id} className={listClassName}>
            {block.items.map((item) => (
              <li key={item.id}>{item.text}</li>
            ))}
          </ul>
        ),
      )}
    </>
  );
}
