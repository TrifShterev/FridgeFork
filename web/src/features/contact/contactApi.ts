import type { ContactValues } from './contactModel';

/**
 * Sends the contact form.
 * TODO: connect to API. There is no contact endpoint in openapi/v1.json yet, so this is a stub that
 * waits briefly and resolves; swap it for the generated mutation hook when the endpoint exists.
 * (Hand-written fetch is not allowed, see AGENTS.md rule 12.)
 */
// eslint-disable-next-line @typescript-eslint/no-unused-vars -- stub: the real call will send the values
export async function submitContactMessage(_values: ContactValues): Promise<void> {
  await new Promise<void>((resolve) => {
    setTimeout(resolve, 800);
  });
}
