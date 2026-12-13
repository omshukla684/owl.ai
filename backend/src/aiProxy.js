function pickProvider(config, kind) {
  const pref = config.defaultAiProvider;
  if (pref === 'groq' && config.groqApiKey) return 'groq';
  if (pref === 'openai' && config.openAiApiKey) return 'openai';
  if (pref === 'gemini' && config.geminiApiKey) return 'gemini';

  if (kind === 'screen') {
    if (config.geminiApiKey) return 'gemini';
    if (config.openAiApiKey) return 'openai';
    if (config.groqApiKey) return 'groq';
  } else {
    if (config.geminiApiKey) return 'gemini';
    if (config.groqApiKey) return 'groq';
    if (config.openAiApiKey) return 'openai';
  }
  return null;
}

function geminiGenConfig(model, temperature, maxOutputTokens, disableThinking) {
  const cfg = { temperature, maxOutputTokens };
  if (disableThinking && model.toLowerCase().includes('2.5-flash')) {
    cfg.thinkingConfig = { thinkingBudget: 0 };
  }
  return cfg;
}

export function createAiProxy(config) {
  return {
    getActiveProviderInfo(kind = 'llm') {
      const provider = pickProvider(config, kind);
      if (!provider) return { provider: 'unconfigured', model: 'none' };
      if (provider === 'gemini') {
        return { provider, model: kind === 'stt' ? config.geminiSttModel : config.geminiLlmModel };
      }
      if (provider === 'groq') {
        return { provider, model: kind === 'stt' ? config.groqSttModel : config.groqLlmModel };
      }
      return { provider, model: kind === 'stt' ? config.openAiSttModel : config.openAiLlmModel };
    },

    async transcribe(wavBuffer, language = 'en') {
      const provider = pickProvider(config, 'stt');
      if (!provider) {
        throw new Error('Server AI keys are not configured. Set GEMINI_API_KEY, GROQ_API_KEY, or OPENAI_API_KEY in backend/.env.');
      }

      if (provider === 'gemini') {
        const model = config.geminiSttModel;
        const url = `https://generativelanguage.googleapis.com/v1beta/models/${encodeURIComponent(model)}:generateContent?key=${encodeURIComponent(config.geminiApiKey)}`;
        const resp = await fetch(url, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            contents: [{
              parts: [
                { text: `Transcribe speech verbatim (lang: ${language}). Output ONLY spoken words; empty if silence/noise.` },
                { inline_data: { mime_type: 'audio/wav', data: wavBuffer.toString('base64') } }
              ]
            }],
            generationConfig: geminiGenConfig(model, 0.0, 256, true)
          })
        });
        const body = await resp.json();
        if (!resp.ok) {
          throw new Error(body?.error?.message || `Gemini STT failed (${resp.status})`);
        }
        const parts = body?.candidates?.[0]?.content?.parts || [];
        return {
          text: parts.map((p) => p.text || '').join('').trim(),
          provider,
          model
        };
      }

      const endpoint = provider === 'groq'
        ? 'https://api.groq.com/openai/v1/audio/transcriptions'
        : 'https://api.openai.com/v1/audio/transcriptions';
      const apiKey = provider === 'groq' ? config.groqApiKey : config.openAiApiKey;
      const model = provider === 'groq' ? config.groqSttModel : config.openAiSttModel;

      const form = new FormData();
      form.append('file', new Blob([wavBuffer], { type: 'audio/wav' }), 'meeting.wav');
      form.append('model', model);
      if (language) form.append('language', language);

      const resp = await fetch(endpoint, {
        method: 'POST',
        headers: { Authorization: `Bearer ${apiKey}` },
        body: form
      });
      const body = await resp.json();
      if (!resp.ok) {
        throw new Error(body?.error?.message || `Whisper STT failed (${resp.status})`);
      }
      return { text: String(body.text || '').trim(), provider, model };
    },

    async streamCompletion({ systemPrompt, userPrompt, pngBuffer = null, fastMode = true }, onDelta) {
      const kind = pngBuffer ? 'screen' : 'llm';
      const provider = pickProvider(config, kind);
      if (!provider) {
        throw new Error('Server AI keys are not configured. Set GEMINI_API_KEY, GROQ_API_KEY, or OPENAI_API_KEY in backend/.env.');
      }

      if (provider === 'gemini') {
        const model = config.geminiLlmModel;
        const url = `https://generativelanguage.googleapis.com/v1beta/models/${encodeURIComponent(model)}:streamGenerateContent?alt=sse&key=${encodeURIComponent(config.geminiApiKey)}`;
        const parts = [{ text: userPrompt }];
        if (pngBuffer && pngBuffer.length > 0) {
          parts.push({ inline_data: { mime_type: 'image/png', data: pngBuffer.toString('base64') } });
        }

        const resp = await fetch(url, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            system_instruction: { parts: [{ text: systemPrompt }] },
            contents: [{ role: 'user', parts }],
            generationConfig: geminiGenConfig(model, 0.3, 1400, fastMode)
          })
        });
        if (!resp.ok) {
          const errText = await resp.text();
          throw new Error(`Gemini error (${resp.status}): ${errText.slice(0, 220)}`);
        }

        await readSseLines(resp.body, (json) => {
          const candParts = json?.candidates?.[0]?.content?.parts || [];
          for (const p of candParts) {
            if (p.text) onDelta(p.text);
          }
        });
        return { provider, model };
      }

      const endpoint = provider === 'groq'
        ? 'https://api.groq.com/openai/v1/chat/completions'
        : 'https://api.openai.com/v1/chat/completions';
      const apiKey = provider === 'groq' ? config.groqApiKey : config.openAiApiKey;
      const model = provider === 'groq' ? config.groqLlmModel : config.openAiLlmModel;

      const userContent = pngBuffer && pngBuffer.length > 0
        ? [
            { type: 'text', text: userPrompt },
            { type: 'image_url', image_url: { url: `data:image/png;base64,${pngBuffer.toString('base64')}` } }
          ]
        : userPrompt;

      const resp = await fetch(endpoint, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Authorization: `Bearer ${apiKey}`
        },
        body: JSON.stringify({
          model,
          stream: true,
          temperature: 0.3,
          max_tokens: 1400,
          messages: [
            { role: 'system', content: systemPrompt },
            { role: 'user', content: userContent }
          ]
        })
      });
      if (!resp.ok) {
        const errText = await resp.text();
        throw new Error(`${provider} error (${resp.status}): ${errText.slice(0, 220)}`);
      }

      await readSseLines(resp.body, (json) => {
        const delta = json?.choices?.[0]?.delta?.content;
        if (delta) onDelta(delta);
      });
      return { provider, model };
    }
  };
}

async function readSseLines(body, onJson) {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';

  while (true) {
    const { done, value } = await reader.read();
    if (done) break;
    buffer += decoder.decode(value, { stream: true });

    let idx;
    while ((idx = buffer.indexOf('\n')) >= 0) {
      const line = buffer.slice(0, idx).trim();
      buffer = buffer.slice(idx + 1);
      if (!line.startsWith('data:')) continue;
      const payload = line.slice(5).trim();
      if (!payload || payload === '[DONE]') continue;
      try {
        onJson(JSON.parse(payload));
      } catch {
        // Ignore partial frames
      }
    }
  }
}

