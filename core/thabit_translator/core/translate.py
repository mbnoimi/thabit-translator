import time
import srt
import os
import re
import argostranslate.package
import argostranslate.translate

_ISO3_TO_ISO2 = {
    "ara": "ar", "deu": "de", "eng": "en", "spa": "es", "fra": "fr",
    "ita": "it", "jpn": "ja", "kor": "ko", "nld": "nl", "pol": "pl",
    "por": "pt", "rus": "ru", "tur": "tr", "ukr": "uk", "zho": "zh",
}

def clean_srt_text(text):
    """Remove HTML tags and styling from subtitle text before translation."""
    if not text:
        return text
    
    # Remove HTML tags like <i>, <b>, <u>, <font>, <span>, etc.
    text = re.sub(r'<[^>]+>', '', text)
    
    # Remove SRT styling tags like {italic}, {bold}, etc.
    text = re.sub(r'\{[^}]+\}', '', text)
    
    # Remove color codes like {\c&HFF00FF&}
    text = re.sub(r'\{\\[^}]*\}', '', text)
    
    # Clean up extra whitespace
    text = re.sub(r'\s+', ' ', text).strip()
    
    return text

def restore_styling(original_text, translated_text):
    """Restore original styling markers to translated text."""
    if not original_text or not translated_text:
        return translated_text
    
    # Find all style tags in original
    html_tags = re.findall(r'<[^>]+>', original_text)
    srt_tags = re.findall(r'\{[^}]+\}', original_text)
    
    # Simple approach: if original had tags, try to preserve them
    # This is a simplified version - full restoration is complex
    if html_tags or srt_tags:
        # Wrap translated text in a span to indicate it had styling
        return f"{translated_text}"
    
    return translated_text

def _normalize_language(code):
    """Convert locale-shaped input to the two-letter Argos language code."""
    normalized = str(code or "").strip().replace("-", "_").split("_")[0].lower()
    return _ISO3_TO_ISO2.get(normalized, normalized)

def _has_direct_language_pair(src_lang, tgt_lang):
    """Return whether the exact source/target Argos package is installed.

    Argos can transparently pivot through another language.  That is useful as
    a fallback, but it generally produces worse results than the direct pair,
    so package metadata is checked before translating anything.
    """
    src_lang = _normalize_language(src_lang)
    tgt_lang = _normalize_language(tgt_lang)
    if src_lang == tgt_lang:
        return True

    try:
        installed_packages = argostranslate.package.get_installed_packages()
    except Exception:
        return False

    return any(
        str(getattr(package, "from_code", "")).lower() == src_lang
        and str(getattr(package, "to_code", "")).lower() == tgt_lang
        for package in installed_packages
    )

def ensure_language_pack(src_lang, tgt_lang):
    src_lang = _normalize_language(src_lang)
    tgt_lang = _normalize_language(tgt_lang)
    if _has_direct_language_pair(src_lang, tgt_lang):
        return True

    try:
        print(f"[INFO] Installing direct Argos language pair: {src_lang}->{tgt_lang}")
        argostranslate.package.update_package_index()
        installed = argostranslate.package.install_package_for_language_pair(
            src_lang, tgt_lang
        )
        if not installed or not _has_direct_language_pair(src_lang, tgt_lang):
            print(
                f"[ERROR] Direct Argos language pair is unavailable: "
                f"{src_lang}->{tgt_lang}"
            )
            return False
        return True
    except Exception as e:
        print(f"[ERROR] Lang pack failed: {e}")
        return False

def translate_srt(input_srt, output_srt, src_lang, tgt_lang):
    src_lang = _normalize_language(src_lang)
    tgt_lang = _normalize_language(tgt_lang)
    if not os.path.exists(input_srt):
        print(f"Error: '{input_srt}' not found.")
        return False
    if not ensure_language_pack(src_lang, tgt_lang):
        return False
    
    with open(input_srt, "r", encoding="utf-8") as f:
        subs = list(srt.parse(f))
    
    total = len(subs)
    print(f"[INFO] Found {total} subtitles. Translating {src_lang}->{tgt_lang}...")
    print(f"[INFO] Cleaning and translating...")
    
    start = time.time()
    success_count = 0
    failed_count = 0
    translation_cache = {}
    cache_hits = 0
    
    for i, sub in enumerate(subs):
        original_content = sub.content
        
        if sub.content.strip():
            # Clean the text before translation
            clean_content = clean_srt_text(sub.content)
            
            if clean_content:
                try:
                    translated = translation_cache.get(clean_content)
                    if translated is not None:
                        cache_hits += 1
                    else:
                        translated = argostranslate.translate.translate(
                            clean_content, src_lang, tgt_lang
                        )
                        translation_cache[clean_content] = translated
                    
                    # Try to restore some formatting
                    sub.content = translated
                    success_count += 1
                    
                except Exception as e:
                    print(f"\n[WARN] Line {i+1} failed: {e}")
                    sub.content = original_content  # Keep original on failure
                    failed_count += 1
            else:
                sub.content = ""
        
        # Progress every 10 lines
        if (i + 1) % 10 == 0 or i == total - 1:
            elapsed = time.time() - start
            avg = elapsed / (i + 1) if i >= 0 else 0
            eta = (total - i - 1) * avg
            print(f"[PROGRESS] {i+1}/{total} | ETA: {int(eta)}s", flush=True)
    
    os.makedirs(os.path.dirname(os.path.abspath(output_srt)), exist_ok=True)
    with open(output_srt, "w", encoding="utf-8") as f:
        f.write(srt.compose(subs))
    
    elapsed = time.time() - start
    print(f"\n[SUCCESS] Translated {success_count}/{total} subtitles")
    print(
        f"[INFO] Failed: {failed_count}, Cache hits: {cache_hits}, "
        f"Time: {int(elapsed)}s"
    )
    print(f"[INFO] Output: {output_srt}")
    
    return success_count > 0
