//! Private local pipe protocol, version 1. u16 LE sample count + mono i16
//! at 16 kHz. Zero ends a segment; EOF drains the last one. UTF-8 lines
//! on stdout, errors on stderr. No audio or transcript history on disk.
use std::io::{self, Read, Write};
use tinyasr::{Event, Models, Options, Session, Word};

fn words<'a>(items: impl Iterator<Item = &'a Word>) -> String {
    let mut text = String::new();
    for word in items {
        if !word.join && !text.is_empty() {
            text.push(' ');
        }
        text.push_str(&word.text);
    }
    text.replace(['\r', '\n', '\t'], " ")
}

fn report(out: &mut impl Write, events: Vec<Event>) -> io::Result<()> {
    for event in events {
        match event {
            Event::Commit(chunk) => writeln!(out, "C\t{}", words(chunk.iter()))?,
            Event::Partial { open, tail } => {
                writeln!(out, "P\t{}", words(open.iter().chain(&tail)))?;
            }
            Event::Eou { .. } => continue,
            // Keep paragraph formatting confined to file transcription.
            Event::Replace(_) => return Err(io::Error::other("Unexpected paragraph replacement")),
        }
    }
    out.flush()
}

pub fn run(engine: &Models) -> Result<(), Box<dyn std::error::Error>> {
    let mut input = io::stdin().lock();
    let mut out = io::stdout().lock();
    // Keep the low-CPU streaming pass greedy, matching the file CLI beam.
    let new_segment = || Session::new(engine, "fa", Options {
        beam: 1,
        low_cpu: true,
        ..Options::default()
    });
    let mut session = new_segment()?;
    writeln!(out, "READY")?;
    out.flush()?;
    let mut bytes = [0u8; 6400];
    let mut samples = Vec::with_capacity(bytes.len() / 2);
    let mut header = [0; 2];
    while input.read(&mut header[..1])? != 0 {
        input.read_exact(&mut header[1..])?;
        let size = usize::from(u16::from_le_bytes(header)) * 2;
        if size == 0 {
            report(&mut out, session.finish())?;
            writeln!(out, "BREAK")?;
            out.flush()?;
            session = new_segment()?;
            continue;
        }
        let frame = bytes.get_mut(..size).ok_or("Oversized PCM frame")?;
        input.read_exact(frame)?;
        samples.clear();
        for pair in frame.chunks_exact(2) {
            samples.push(i16::from_le_bytes([pair[0], pair[1]]) as f32 / 32768.0);
        }
        report(&mut out, session.push(&samples))?;
    }
    report(&mut out, session.finish())?;
    writeln!(out, "DONE")?;
    out.flush()?;
    Ok(())
}
