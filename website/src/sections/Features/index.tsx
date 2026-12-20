import './styles.css';

import type { FC, ReactNode } from 'react';

import {
  FileTextIcon,
  ImageIcon,
  LockIcon,
  MonitorIcon,
  PlayIcon,
  ScanSearchIcon,
  ShieldIcon,
  SparkleIcon,
  UsersIcon,
} from '../../components/Icons';

interface Feature {
  icon: ReactNode;
  title: string;
  description: string;
}

const FEATURES: Feature[] = [
  {
    icon: <SparkleIcon />,
    title: 'Search by meaning',
    description:
      'Every file becomes a vector, so “warranty card for the fridge” finds the scan even when it never says warranty. Keyword matches are merged in, with highlighted snippets, and filters narrow by path, type, date, size or machine.',
  },
  {
    icon: <FileTextIcon />,
    title: 'Reads inside your files',
    description:
      'Text from PDFs, Word, Excel and PowerPoint files and plain text, OCR of scanned pages and images, tags of songs, and details of photos and videos. Files without an extension are recognised by their contents.',
  },
  {
    icon: <ImageIcon />,
    title: 'Knows what a photo shows',
    description:
      'A vision model writes a short description of each photo, scanned page and video frame, and that description is searchable too. It runs on your own GPU, or on a cloud model you add.',
  },
  {
    icon: <ScanSearchIcon />,
    title: 'Search with a picture',
    description:
      'Drop, paste or pick a photo to find the ones that look like it, or open Similar images from any preview. Words find pictures by how they look, even before they have a description.',
  },
  {
    icon: <UsersIcon />,
    title: 'People',
    description:
      'Faces in your photos and videos are grouped into people. Name someone once, then find every photo of them, alone or with other words and filters.',
  },
  {
    icon: <PlayIcon />,
    title: 'Open files in the browser',
    description:
      'Play videos and songs, read PDFs, and view Word, Excel and PowerPoint pages right in the preview, or download the file. It streams from the computer that has it; the server keeps no copy.',
  },
  {
    icon: <MonitorIcon />,
    title: 'Every computer, one search',
    description:
      'An indexer on each Windows and Linux machine watches the folders you pick and keeps the index current as files change. See its status, queue and logs, and change its folders, from the Machines page.',
  },
  {
    icon: <LockIcon />,
    title: 'Accounts and sharing',
    description:
      'Everyone signs in with their own account and sees only the machines shared with them. The owner of a machine decides who can search it.',
  },
  {
    icon: <ShieldIcon />,
    title: 'Explicit images hidden',
    description:
      'Each image is rated safe, sensitive or explicit. Explicit ones stay out of results unless you choose to see them, blurred until clicked, and the choice resets every visit.',
  },
];

export const Features: FC = () => (
  <section className='section features' id='features'>
    <div className='inner'>
      <header className='head'>
        <p className='eyebrow'>What it does</p>
        <h2 className='title'>Search that understands your files</h2>
        <p className='subtitle'>
          File names only get you so far. Nunam searches what is written in a
          document and what is shown in a photo.
        </p>
      </header>

      <div className='features-grid'>
        {FEATURES.map((feature) => (
          <article key={feature.title} className='card'>
            <span className='icon'>{feature.icon}</span>
            <h3 className='title'>{feature.title}</h3>
            <p className='desc'>{feature.description}</p>
          </article>
        ))}
      </div>
    </div>
  </section>
);
