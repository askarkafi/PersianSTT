use std::env;
use std::fs::{self, File};
use std::io::{BufWriter, Read, Write};
use std::path::Path;
use std::process::{Command, ExitCode, Stdio};
use std::time::Instant;
use tinyasr::{Models, Transcription, SAMPLE_RATE};

mod live;

const USAGE: &str = "persianstt INPUT OUTPUT.txt [fa|en-fa] [threads=4]\npersianstt --live [fa|en-fa] THREADS";

fn transcribe(mut stream: impl Read, models: &Models) -> Result<String, String> {
    let mut decoder = Transcription::new(models, "fa", 1)?;
    let mut bytes = vec![0; SAMPLE_RATE as usize * 5 * 4];
    let mut samples = Vec::with_capacity(bytes.len() / 4);
    let mut text = String::new();
    let mut next_report = 60.0;
    loop {
        let mut count = 0;
        while count < bytes.len() {
            let n = stream.read(&mut bytes[count..]).map_err(|e| e.to_string())?;
            if n == 0 {
                break;
            }
            count += n;
        }
        if count % 4 != 0 {
            return Err("Incomplete PCM sample".into());
        }
        samples.clear();
        for chunk in bytes[..count].chunks_exact(4) {
            samples.push(f32::from_le_bytes(chunk.try_into().unwrap()));
        }
        decoder.push(&samples);
        let eof = count < bytes.len();
        if eof {
            decoder.finish();
        }
        for words in decoder.by_ref() {
            for word in words {
                if !word.join && !text.is_empty() && !text.ends_with('\n') && !word.text.starts_with('\n') {
                    text.push(' ');
                }
                text.push_str(&word.text);
            }
        }
        if eof {
            eprintln!("audio_seconds={:.2}", decoder.duration());
            return Ok(text);
        }
        if decoder.position() >= next_report {
            eprintln!("processed_seconds={:.1}", decoder.position());
            next_report += 60.0;
        }
    }
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let started = Instant::now();
    let args: Vec<_> = env::args_os().skip(1).collect();
    if args.len() == 1 && args[0] == "--help" {
        println!("{USAGE}");
        return Ok(());
    }
    if !(2..=4).contains(&args.len()) {
        return Err(USAGE.into());
    }
    let live = args[0] == "--live";
    if live && args.len() != 3 {
        return Err(USAGE.into());
    }
    let params = if live { &args[1..] } else { &args[2..] };
    let pack = params.first().map_or("fa", |arg| arg.to_str().unwrap_or(""));
    let threads: usize = params.get(1).map_or("4", |arg| arg.to_str().unwrap_or("")).parse()?;
    if !matches!(pack, "fa" | "en-fa") || !(1..=64).contains(&threads) {
        return Err(USAGE.into());
    }
    let input = Path::new(&args[0]);
    let output = Path::new(&args[1]);
    if !live {
        if !input.is_file() || output.extension().is_none_or(|ext| !ext.eq_ignore_ascii_case("txt")) {
            return Err(USAGE.into());
        }
        if output.try_exists()? {
            return Err("Output already exists".into());
        }
    }
    let exe = env::current_exe()?;
    let dir = exe.parent().unwrap();
    let models = dir.join("models");
    let mut engine = Models::load_file(models.join(format!("{pack}.tzf")), models.join("silero_vad.onnx"))?;
    engine.set_threads(threads);
    if live {
        return live::run(&engine);
    }
    engine.set_para_file(Some(&models.join("tinypar.tpar")))?;
    let input = input.canonicalize()?;
    let local = dir.join("ffmpeg.exe");
    let mut child = Command::new(local)
        .args(["-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file", "-i"])
        .arg(input)
        .args(["-map", "0:a:0", "-ac", "1", "-ar", "16000", "-f", "f32le", "pipe:1"])
        .stdout(Stdio::piped())
        .spawn()?;
    let result = transcribe(child.stdout.take().unwrap(), &engine);
    if result.is_err() {
        let _ = child.kill();
    }
    let status = child.wait()?;
    let text = result?;
    if !status.success() {
        return Err(format!("FFmpeg failed ({status})").into());
    }
    let file = File::create_new(output)?;
    let mut writer = BufWriter::new(file);
    if let Err(err) = writeln!(writer, "{}", text.trim()).and_then(|_| writer.flush()) {
        drop(writer);
        let _ = fs::remove_file(output);
        return Err(err.into());
    }
    eprintln!("model={pack} threads={threads} elapsed_seconds={:.3}", started.elapsed().as_secs_f64());
    Ok(())
}

fn main() -> ExitCode {
    match run() {
        Ok(()) => ExitCode::SUCCESS,
        Err(err) => {
            eprintln!("PersianSTT: {err}");
            ExitCode::FAILURE
        }
    }
}
