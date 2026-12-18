using System;
using System.Collections.Generic;
using System.Text;
using Coppe.Core;
using Windows.AI.MachineLearning;

namespace Coppe.Windows
{
    /// <summary>国立国会図書館の NDLOCR-Lite のモデルで、1行の画像を読む。動かす仕組みは Windows に付いているものを使う。</summary>
    internal sealed class FineReader : IDisposable
    {
        private readonly LearningModel _model;
        private readonly LearningModelSession _session;
        private readonly string[] _chars;
        private readonly string _input;

        public FineReader(string model)
        {
            _model = LearningModel.LoadFromFilePath(model);
            _session = new LearningModelSession(_model, new LearningModelDevice(LearningModelDeviceKind.Cpu));
            _input = _model.InputFeatures[0].Name;
            _chars = _model.Metadata["chars"].Split('\n');
        }

        public void Dispose()
        {
            _session.Dispose();
            _model.Dispose();
        }

        /// <summary>1行を読む。line の場所は pixels（BGRA）の中のもの。sure は、一番自信のない文字の確かさ。</summary>
        public string Read(List<ReadLayout.Piece> line, byte[] pixels, int width, int height, out float sure)
        {
            var text = new StringBuilder();
            sure = 1;
            foreach (FineParts.Box box in FineParts.Split(line, pixels, width, height))
            {
                var binding = new LearningModelBinding(_session);
                binding.Bind(_input, TensorFloat.CreateFromArray(new long[] { 1, 3, FineParts.High, FineParts.Wide }, FineParts.Scale(pixels, width, box)));
                LearningModelEvaluationResult result = _session.Evaluate(binding, "");
                IReadOnlyList<long> ids = ((TensorInt64Bit)result.Outputs["ids"]).GetAsVectorView();
                IReadOnlyList<float> probabilities = ((TensorFloat)result.Outputs["sure"]).GetAsVectorView();
                for (int i = 0; i < ids.Count && ids[i] != 0; i++)
                {
                    text.Append(_chars[(int)ids[i] - 1]);
                    sure = Math.Min(sure, probabilities[i]);
                }
            }
            return text.ToString();
        }
    }
}
