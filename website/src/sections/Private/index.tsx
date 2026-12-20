import './styles.css';

import type { FC } from 'react';
import { Link } from 'react-router';

const POINTS = [
  {
    title: 'Your files stay where they are',
    text: 'The indexer never copies a file. The server gets its path, details, extracted text and one preview image of at most 1568 pixels. Playing or downloading a file reads just the part asked for, and the server keeps none of it.',
  },
  {
    title: 'AI on your own hardware',
    text: 'Descriptions and vectors come from models on your own GPU through Ollama; faces and image search run on the server itself. A cloud model can describe images too, but only if you add one, and a safety check keeps private photos away from it.',
  },
  {
    title: 'One token per machine',
    text: 'Each indexer signs in with its own token, which reads and writes only its own machine’s files. Remove the machine and the token stops working. The database is never on the network.',
  },
  {
    title: 'Least privilege on each computer',
    text: 'The indexer runs as its own service account, a virtual account on Windows and a sandboxed systemd user on Linux, with read access to the folders you choose.',
  },
];

export const Private: FC = () => (
  <section className='section private' id='private'>
    <div className='inner'>
      <header className='head'>
        <p className='eyebrow'>Privacy</p>
        <h2 className='title'>Your files stay at home</h2>
        <p className='subtitle'>
          Your documents and photos are the most personal data you have. Nunam
          keeps them, and the models that read them, on your own hardware.
          Nothing goes to a cloud service unless you choose one.
        </p>
      </header>

      <div className='points'>
        {POINTS.map((p) => (
          <article key={p.title} className='point'>
            <h3 className='title'>{p.title}</h3>
            <p className='text'>{p.text}</p>
          </article>
        ))}
      </div>

      <p className='more'>
        <Link to='/docs/overview#what-leaves-each-computer'>
          What the server stores, in detail
        </Link>
      </p>
    </div>
  </section>
);
