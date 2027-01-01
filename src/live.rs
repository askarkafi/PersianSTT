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
    let mut first_header = true;
    let mut zeros = 0usize;
    let mut age = 0usize;
    // A long idle render endpoint produces digital zeros for minutes. Do not
    // keep feeding the encoder after its own VAD and endpoint window expire.
    const IDLE: usize = 5 * 16_000;
    const PREROLL: usize = 4_800;
    while input.read(&mut header[..1])? != 0 {
        input.read_exact(&mut header[1..])?;
        // .NET Framework can flush Console.InputEncoding's UTF-8 preamble
        // when creating StandardInput, before the GUI gets its raw pipe.
        // EF BB is outside the valid 0..=3200 sample counts. Only accept it
        // once, before the first frame. Never scan or strip the PCM itself.
        if first_header && header == [0xef, 0xbb] {
            let mut last = [0];
            input.read_exact(&mut last)?;
            if last != [0xbf] {
                return Err("Invalid stream preamble".into());
            }
            input.read_exact(&mut header)?;
        }
        first_header = false;
        let size = usize::from(u16::from_le_bytes(header)) * 2;
        if size == 0 {
            report(&mut out, session.finish())?;
            writeln!(out, "BREAK")?;
            out.flush()?;
            session = new_segment()?;
            zeros = 0;
            age = 0;
            continue;
        }
        let frame = bytes.get_mut(..size).ok_or("Oversized PCM frame")?;
        input.read_exact(frame)?;
        samples.clear();
        for pair in frame.chunks_exact(2) {
            samples.push(i16::from_le_bytes([pair[0], pair[1]]) as f32 / 32768.0);
        }
        let blank = samples.iter().all(|&x| x == 0.0);
        if zeros >= IDLE {
            if blank {
                continue;
            }
            report(&mut out, session.push(&[0.0; PREROLL]))?;
        }
        zeros = if blank { zeros + samples.len() } else { 0 };
        age += samples.len();
        report(&mut out, session.push(&samples))?;
        // Bound a pathological non-ending segment, including low-level noise.
        // Reset the decoder, never the model weights or saved audio.
        if zeros >= IDLE || age >= 16_000 * 20 * 60 {
            report(&mut out, session.finish())?;
            writeln!(out, "BREAK")?;
            out.flush()?;
            session = new_segment()?;
            age = 0;
        }
    }
    report(&mut out, session.finish())?;
    writeln!(out, "DONE")?;
    out.flush()?;
    Ok(())
}
