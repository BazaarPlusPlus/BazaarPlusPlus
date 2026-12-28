package com.bazaarplusplus.android.loader;

import org.json.JSONException;
import org.json.JSONObject;

public final class RuntimeFacts {
    public final String loaderTag;
    public final String runtimeZipSha256;
    public final String nonManagedPayloadDigest;

    RuntimeFacts(String loaderTag, String runtimeZipSha256, String nonManagedPayloadDigest) {
        this.loaderTag = loaderTag;
        this.runtimeZipSha256 = runtimeZipSha256;
        this.nonManagedPayloadDigest = nonManagedPayloadDigest;
    }

    public static RuntimeFacts parse(String text) throws JSONException {
        JSONObject json = new JSONObject(text);
        if (json.getInt("schemaVersion") != 1) throw new JSONException("Unknown bpp-runtime.json schemaVersion");
        String digest = json.isNull("nonManagedPayloadDigest") ? null : json.getString("nonManagedPayloadDigest");
        return new RuntimeFacts(json.getJSONObject("loader").getString("tag"), json.getString("runtimeZipSha256"), digest);
    }
}
