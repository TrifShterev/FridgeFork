import { useSendContactMessage } from '../../api/generated/endpoints/contact/contact';
import { ContactForm } from './ContactForm';
import { isSubjectId, type ContactValues } from './contactModel';

/** The contact form wired to `POST /api/v1/contact` through the generated mutation. */
export function ConnectedContactForm() {
  const mutation = useSendContactMessage();

  /** Values are trimmed and an empty company is sent as null. The Turnstile token goes in the body. */
  function send(values: ContactValues, turnstileToken: string): Promise<void> {
    if (!isSubjectId(values.subject)) return Promise.reject(new Error('No subject chosen'));
    const company = values.company.trim();
    return mutation.mutateAsync({
      data: {
        name: values.name.trim(),
        email: values.email.trim(),
        company: company === '' ? null : company,
        subject: values.subject,
        message: values.message.trim(),
        consent: values.consent,
        turnstileToken,
      },
    });
  }

  return <ContactForm onSubmit={send} />;
}
